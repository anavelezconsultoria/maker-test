import * as cdk from 'aws-cdk-lib';
import * as ec2 from 'aws-cdk-lib/aws-ec2';
import * as ecr from 'aws-cdk-lib/aws-ecr';
import * as ecs from 'aws-cdk-lib/aws-ecs';
import * as ecsPatterns from 'aws-cdk-lib/aws-ecs-patterns';
import * as kms from 'aws-cdk-lib/aws-kms';
import * as logs from 'aws-cdk-lib/aws-logs';
import * as rds from 'aws-cdk-lib/aws-rds';
import * as s3 from 'aws-cdk-lib/aws-s3';
import { Construct } from 'constructs';

export interface AppStackProps extends cdk.StackProps {
  readonly stage: string;
  readonly desiredCount: number;
  readonly vpc: ec2.IVpc;
  readonly signingKey: kms.IKey;
  readonly policyBucket: s3.IBucket;
  readonly db: rds.DatabaseInstance;
  readonly apiLogGroup: logs.ILogGroup;
}

/**
 * Aplicación: ECR + ECS Fargate (ALB) + IAM al task role.
 * Lifecycle rápido — se redespliega con cada release. Aislado del resto para
 * que un push de imagen no toque red, datos, ni retención de logs (ADR-0007).
 */
export class AppStack extends cdk.Stack {
  public readonly repo: ecr.IRepository;

  constructor(scope: Construct, id: string, props: AppStackProps) {
    super(scope, id, props);

    const isProd = props.stage === 'prod';
    const removalPolicy = isProd ? cdk.RemovalPolicy.RETAIN : cdk.RemovalPolicy.DESTROY;

    // Repositorio de la imagen (la publica el pipeline).
    this.repo = new ecr.Repository(this, 'ApiRepo', {
      repositoryName: `atlas-pars-${props.stage}`,
      imageScanOnPush: true,
      removalPolicy,
      emptyOnDelete: !isProd,
    });

    const cluster = new ecs.Cluster(this, 'Cluster', { vpc: props.vpc, containerInsights: true });

    const service = new ecsPatterns.ApplicationLoadBalancedFargateService(this, 'Service', {
      cluster,
      cpu: isProd ? 512 : 256,
      memoryLimitMiB: isProd ? 1024 : 512,
      desiredCount: props.desiredCount,
      publicLoadBalancer: true,
      taskImageOptions: {
        image: ecs.ContainerImage.fromEcrRepository(this.repo, 'latest'),
        containerPort: 8080,
        logDriver: ecs.LogDrivers.awsLogs({ streamPrefix: 'atlas', logGroup: props.apiLogGroup }),
        // Plaintext: solo config NO sensible. Cero credenciales aquí (ADR-0009).
        environment: {
          ASPNETCORE_URLS: 'http://+:8080',
          Atlas__Persistence: 'Postgres',
          Atlas__PolicyEngine: 'Opa',
          // Source S3 del bundle (ADR-0001): cambio de política = subir bundle, no redeploy.
          Atlas__PolicyBundle__Source: 'S3',
          Atlas__PolicyBundle__BucketName: props.policyBucket.bucketName,
          Atlas__PolicyBundle__Key: 'bundles/policy-bundle.tar.gz',
          Atlas__Signing: 'Kms',
          Atlas__Kms__SigningKeyAlias: `alias/atlas-decision-signing-${props.stage}`,
        },
        // Secrets: ECS resuelve estos referrers contra AWS Secrets Manager y los inyecta como env
        // vars al contenedor ANTES de arrancar (ADR-0009). La app los lee con el mismo nombre que
        // en local (donde vienen de deploy/.env). Cero credenciales viajan por el repo ni por la
        // task definition en plaintext; cdk synth muestra el bloque "Secrets:" con el ARN del
        // secret resuelto en runtime por el agente de ECS con el task execution role.
        secrets: {
          Atlas__Db__AppRolePassword: ecs.Secret.fromSecretsManager(props.db.secret!, 'password'),
        },
      },
    });

    service.targetGroup.configureHealthCheck({
      path: '/healthz',
      healthyHttpCodes: '200',
      interval: cdk.Duration.seconds(15),
    });

    // Conectividad app -> RDS. Se declara explícitamente en este stack (NO via db.connections.allowDefaultPortFrom)
    // para evitar el ciclo cross-stack: el helper coloca la ingress en el stack donde vive el SG del DB
    // (DataStack), lo que generaría DataStack -> AppStack y, sumado a AppStack -> DataStack, un ciclo.
    const dbSecurityGroupId = props.db.connections.securityGroups[0].securityGroupId;
    const fargateSecurityGroupId = service.service.connections.securityGroups[0].securityGroupId;
    new ec2.CfnSecurityGroupIngress(this, 'DbIngressFromFargate', {
      groupId: dbSecurityGroupId,
      sourceSecurityGroupId: fargateSecurityGroupId,
      ipProtocol: 'tcp',
      fromPort: 5432,
      toPort: 5432,
      description: 'Fargate service to RDS PostgreSQL',
    });

    // --- Principio de menor privilegio: permisos exactos al task role ---
    const taskRole = service.taskDefinition.taskRole;
    props.signingKey.grant(taskRole, 'kms:Sign', 'kms:GetPublicKey');
    props.policyBucket.grantRead(taskRole);
    props.db.secret?.grantRead(taskRole);

    new cdk.CfnOutput(this, 'AlbDnsName', { value: service.loadBalancer.loadBalancerDnsName });
    new cdk.CfnOutput(this, 'ApiRepoUri', { value: this.repo.repositoryUri });
  }
}
