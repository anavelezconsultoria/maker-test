import * as cdk from 'aws-cdk-lib';
import { Construct } from 'constructs';
import * as ec2 from 'aws-cdk-lib/aws-ec2';
import * as ecs from 'aws-cdk-lib/aws-ecs';
import * as ecsPatterns from 'aws-cdk-lib/aws-ecs-patterns';
import * as ecr from 'aws-cdk-lib/aws-ecr';
import * as rds from 'aws-cdk-lib/aws-rds';
import * as kms from 'aws-cdk-lib/aws-kms';
import * as s3 from 'aws-cdk-lib/aws-s3';
import * as logs from 'aws-cdk-lib/aws-logs';

export interface AtlasStackProps extends cdk.StackProps {
  readonly stage: string;
  readonly rdsInstanceClass: string;
  readonly multiAz: boolean;
  readonly desiredCount: number;
}

/**
 * Stack de Atlas-PARS. Un solo código parametrizado por entorno (ADR-0006).
 * Principio de menor privilegio: el task role solo recibe los permisos exactos
 * (kms:Sign sobre la clave de firma, lectura del bucket de bundles y del secreto de BD).
 */
export class AtlasStack extends cdk.Stack {
  constructor(scope: Construct, id: string, props: AtlasStackProps) {
    super(scope, id, props);

    const isProd = props.stage === 'prod';
    const removalPolicy = isProd ? cdk.RemovalPolicy.RETAIN : cdk.RemovalPolicy.DESTROY;

    const vpc = new ec2.Vpc(this, 'Vpc', {
      maxAzs: props.multiAz ? 3 : 2,
      natGateways: props.multiAz ? 2 : 1,
    });

    // Clave de firma ES256 (ADR-0002). La clave privada nunca sale de KMS.
    const signingKey = new kms.Key(this, 'DecisionSigningKey', {
      keySpec: kms.KeySpec.ECC_NIST_P256,
      keyUsage: kms.KeyUsage.SIGN_VERIFY,
      alias: `alias/atlas-decision-signing-${props.stage}`,
      description: 'ES256 signing key for Atlas decisions',
      enableKeyRotation: false, // las CMK asimétricas no soportan rotación automática; se rota por alias (RUNBOOK)
      removalPolicy,
    });

    // Bucket de bundles de políticas OPA (versionados por hash).
    const policyBucket = new s3.Bucket(this, 'PolicyBundles', {
      bucketName: `atlas-policy-bundles-${props.stage}-${this.account}`,
      encryption: s3.BucketEncryption.S3_MANAGED,
      blockPublicAccess: s3.BlockPublicAccess.BLOCK_ALL,
      enforceSSL: true,
      versioned: true,
      removalPolicy,
      autoDeleteObjects: !isProd,
    });

    // Repositorio de la imagen del servicio (la imagen se publica desde el pipeline).
    const repo = new ecr.Repository(this, 'ApiRepo', {
      repositoryName: `atlas-pars-${props.stage}`,
      imageScanOnPush: true,
      removalPolicy,
      emptyOnDelete: !isProd,
    });

    // PostgreSQL gestionado. Credenciales generadas en Secrets Manager (nada hardcoded).
    const db = new rds.DatabaseInstance(this, 'Database', {
      engine: rds.DatabaseInstanceEngine.postgres({ version: rds.PostgresEngineVersion.VER_16 }),
      instanceType: new ec2.InstanceType(props.rdsInstanceClass),
      vpc,
      vpcSubnets: { subnetType: ec2.SubnetType.PRIVATE_WITH_EGRESS },
      credentials: rds.Credentials.fromGeneratedSecret('atlas_owner'),
      databaseName: 'atlas',
      multiAz: props.multiAz,
      allocatedStorage: 20,
      storageEncrypted: true,
      backupRetention: cdk.Duration.days(isProd ? 14 : 1),
      deletionProtection: isProd,
      removalPolicy,
    });

    const logGroup = new logs.LogGroup(this, 'ApiLogs', {
      logGroupName: `/atlas-pars/${props.stage}/api`,
      retention: isProd ? logs.RetentionDays.SIX_MONTHS : logs.RetentionDays.ONE_WEEK,
      removalPolicy,
    });

    const cluster = new ecs.Cluster(this, 'Cluster', { vpc, containerInsights: true });

    const service = new ecsPatterns.ApplicationLoadBalancedFargateService(this, 'Service', {
      cluster,
      cpu: isProd ? 512 : 256,
      memoryLimitMiB: isProd ? 1024 : 512,
      desiredCount: props.desiredCount,
      publicLoadBalancer: true,
      taskImageOptions: {
        image: ecs.ContainerImage.fromEcrRepository(repo, 'latest'),
        containerPort: 8080,
        logDriver: ecs.LogDrivers.awsLogs({ streamPrefix: 'atlas', logGroup }),
        environment: {
          ASPNETCORE_URLS: 'http://+:8080',
          Atlas__Persistence: 'Postgres',
          Atlas__PolicyEngine: 'Opa',
          Atlas__Signing: 'Kms',
          Atlas__Kms__SigningKeyAlias: `alias/atlas-decision-signing-${props.stage}`,
          Atlas__PolicyBucket: policyBucket.bucketName,
          Atlas__DbSecretArn: db.secret?.secretArn ?? '',
        },
      },
    });

    service.targetGroup.configureHealthCheck({
      path: '/healthz',
      healthyHttpCodes: '200',
      interval: cdk.Duration.seconds(15),
    });

    // Conectividad a la base de datos.
    db.connections.allowDefaultPortFrom(service.service, 'Fargate service to RDS');

    // --- Principio de menor privilegio: permisos exactos al task role ---
    const taskRole = service.taskDefinition.taskRole;
    signingKey.grant(taskRole, 'kms:Sign', 'kms:GetPublicKey');
    policyBucket.grantRead(taskRole);
    db.secret?.grantRead(taskRole);

    new cdk.CfnOutput(this, 'AlbDnsName', { value: service.loadBalancer.loadBalancerDnsName });
    new cdk.CfnOutput(this, 'SigningKeyAlias', { value: `alias/atlas-decision-signing-${props.stage}` });
    new cdk.CfnOutput(this, 'PolicyBucketName', { value: policyBucket.bucketName });
  }
}
