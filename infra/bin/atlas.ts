#!/usr/bin/env node
import * as cdk from 'aws-cdk-lib';
import { NetworkStack } from '../lib/network-stack';
import { DataStack } from '../lib/data-stack';
import { ObservabilityStack } from '../lib/observability-stack';
import { AppStack } from '../lib/app-stack';

const app = new cdk.App();

type Stage = 'dev' | 'staging' | 'prod';

// 4 stacks por entorno, separados por lifecycle (ADR-0007). El stage se pasa por contexto:
//   cdk synth --context stage=dev|staging|prod
const stage = (app.node.tryGetContext('stage') ?? 'dev') as Stage;

interface StageConfig {
  region: string;
  rdsInstanceClass: string;
  multiAz: boolean;
  desiredCount: number;
}

const config: Record<Stage, StageConfig> = {
  dev: { region: 'us-east-1', rdsInstanceClass: 't4g.micro', multiAz: false, desiredCount: 1 },
  staging: { region: 'us-east-1', rdsInstanceClass: 't4g.small', multiAz: false, desiredCount: 2 },
  prod: { region: 'us-east-1', rdsInstanceClass: 'r7g.large', multiAz: true, desiredCount: 3 },
};

const cfg = config[stage];
const env = { account: process.env.CDK_DEFAULT_ACCOUNT, region: cfg.region };
const tags = { Project: 'atlas-pars', Environment: stage, ManagedBy: 'cdk' };

const network = new NetworkStack(app, `atlas-pars-${stage}-network`, {
  env,
  tags,
  stage,
  multiAz: cfg.multiAz,
});

const observability = new ObservabilityStack(app, `atlas-pars-${stage}-observability`, {
  env,
  tags,
  stage,
});

const data = new DataStack(app, `atlas-pars-${stage}-data`, {
  env,
  tags,
  stage,
  vpc: network.vpc,
  rdsInstanceClass: cfg.rdsInstanceClass,
  multiAz: cfg.multiAz,
});

new AppStack(app, `atlas-pars-${stage}-app`, {
  env,
  tags,
  stage,
  desiredCount: cfg.desiredCount,
  vpc: network.vpc,
  signingKey: data.signingKey,
  policyBucket: data.policyBucket,
  db: data.db,
  apiLogGroup: observability.apiLogGroup,
});

app.synth();
