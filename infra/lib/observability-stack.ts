import * as cdk from 'aws-cdk-lib';
import * as logs from 'aws-cdk-lib/aws-logs';
import { Construct } from 'constructs';

export interface ObservabilityStackProps extends cdk.StackProps {
  readonly stage: string;
}

/**
 * Observabilidad: log groups con retención por entorno.
 * Separado del AppStack para que la retención (decisión de compliance) viva
 * independiente del ciclo de deploy de la app (ADR-0007).
 */
export class ObservabilityStack extends cdk.Stack {
  public readonly apiLogGroup: logs.ILogGroup;

  constructor(scope: Construct, id: string, props: ObservabilityStackProps) {
    super(scope, id, props);

    const isProd = props.stage === 'prod';
    const removalPolicy = isProd ? cdk.RemovalPolicy.RETAIN : cdk.RemovalPolicy.DESTROY;

    this.apiLogGroup = new logs.LogGroup(this, 'ApiLogs', {
      logGroupName: `/atlas-pars/${props.stage}/api`,
      retention: isProd ? logs.RetentionDays.SIX_MONTHS : logs.RetentionDays.ONE_WEEK,
      removalPolicy,
    });

    new cdk.CfnOutput(this, 'ApiLogGroupName', { value: this.apiLogGroup.logGroupName });
  }
}
