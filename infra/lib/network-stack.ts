import * as cdk from 'aws-cdk-lib';
import * as ec2 from 'aws-cdk-lib/aws-ec2';
import { Construct } from 'constructs';

export interface NetworkStackProps extends cdk.StackProps {
  readonly stage: string;
  readonly multiAz: boolean;
}

/**
 * Red base: VPC con subnets públicas y privadas-con-egress.
 * Lifecycle lento (cambios raros) — separado del resto para que un deploy
 * de la app no toque infraestructura de red (ADR-0007).
 */
export class NetworkStack extends cdk.Stack {
  public readonly vpc: ec2.IVpc;

  constructor(scope: Construct, id: string, props: NetworkStackProps) {
    super(scope, id, props);

    this.vpc = new ec2.Vpc(this, 'Vpc', {
      maxAzs: props.multiAz ? 3 : 2,
      natGateways: props.multiAz ? 2 : 1,
    });

    new cdk.CfnOutput(this, 'VpcId', { value: this.vpc.vpcId });
  }
}
