import * as cdk from 'aws-cdk-lib';
import * as ec2 from 'aws-cdk-lib/aws-ec2';
import * as kms from 'aws-cdk-lib/aws-kms';
import * as rds from 'aws-cdk-lib/aws-rds';
import * as s3 from 'aws-cdk-lib/aws-s3';
import * as s3deploy from 'aws-cdk-lib/aws-s3-deployment';
import { Construct } from 'constructs';
import * as path from 'path';

export interface DataStackProps extends cdk.StackProps {
  readonly stage: string;
  readonly vpc: ec2.IVpc;
  readonly rdsInstanceClass: string;
  readonly multiAz: boolean;
}

/**
 * Datos: KMS (firma), S3 (bundles de políticas) y RDS PostgreSQL (audit append-only).
 * Lifecycle lento + blast radius alto. Separado para que un cambio de la app no
 * pueda mover RDS ni la CMK por accidente (ADR-0007).
 *
 * El bundle de políticas se sube desde el árbol del repo via BucketDeployment:
 * cambio de política = subir bundle, NO redeploy de la app (ADR-0001).
 */
export class DataStack extends cdk.Stack {
  public readonly signingKey: kms.IKey;
  public readonly policyBucket: s3.IBucket;
  public readonly db: rds.DatabaseInstance;

  constructor(scope: Construct, id: string, props: DataStackProps) {
    super(scope, id, props);

    const isProd = props.stage === 'prod';
    const removalPolicy = isProd ? cdk.RemovalPolicy.RETAIN : cdk.RemovalPolicy.DESTROY;

    // Clave de firma ES256 (ADR-0002). La clave privada nunca sale de KMS.
    this.signingKey = new kms.Key(this, 'DecisionSigningKey', {
      keySpec: kms.KeySpec.ECC_NIST_P256,
      keyUsage: kms.KeyUsage.SIGN_VERIFY,
      alias: `alias/atlas-decision-signing-${props.stage}`,
      description: 'ES256 signing key for Atlas decisions',
      enableKeyRotation: false, // CMK asimétricas: rotación por alias (RUNBOOK §1).
      removalPolicy,
    });

    // Bucket de bundles de políticas OPA (versionados — la versión activa vive en bundles/active.tar.gz).
    this.policyBucket = new s3.Bucket(this, 'PolicyBundles', {
      bucketName: `atlas-policy-bundles-${props.stage}-${this.account}`,
      encryption: s3.BucketEncryption.S3_MANAGED,
      blockPublicAccess: s3.BlockPublicAccess.BLOCK_ALL,
      enforceSSL: true,
      versioned: true,
      removalPolicy,
      autoDeleteObjects: !isProd,
    });

    // Sube el bundle al bucket en cada deploy de DataStack. Source of truth: policies/build/
    // (output canonico de `opa build -t wasm policies/`). El mismo path lo lee el .NET via
    // EmbeddedResource Link como fallback dev/tests — un solo artefacto, dos caminos.
    // Cambio de política = subir bundle, no redeploy de app.
    new s3deploy.BucketDeployment(this, 'PublishPolicyBundle', {
      sources: [s3deploy.Source.asset(path.join(__dirname, '..', '..', 'policies', 'build'))],
      destinationBucket: this.policyBucket,
      destinationKeyPrefix: 'bundles',
      include: ['policy-bundle.tar.gz'],
      retainOnDelete: isProd,
      contentType: 'application/gzip',
    });

    // PostgreSQL gestionado. Credenciales en Secrets Manager (nada hardcoded).
    this.db = new rds.DatabaseInstance(this, 'Database', {
      engine: rds.DatabaseInstanceEngine.postgres({ version: rds.PostgresEngineVersion.VER_16 }),
      instanceType: new ec2.InstanceType(props.rdsInstanceClass),
      vpc: props.vpc,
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

    new cdk.CfnOutput(this, 'SigningKeyAlias', { value: `alias/atlas-decision-signing-${props.stage}` });
    new cdk.CfnOutput(this, 'PolicyBucketName', { value: this.policyBucket.bucketName });
    new cdk.CfnOutput(this, 'DbSecretArn', { value: this.db.secret?.secretArn ?? '' });
  }
}
