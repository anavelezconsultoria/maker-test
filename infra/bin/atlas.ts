#!/usr/bin/env node
import * as cdk from 'aws-cdk-lib';
import { AtlasStack } from '../lib/atlas-stack';

const app = new cdk.App();

type Stage = 'dev' | 'staging' | 'prod';

// Un solo código, N entornos (ADR-0006). El stage se pasa por contexto:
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

new AtlasStack(app, `atlas-pars-${stage}`, {
  env: { account: process.env.CDK_DEFAULT_ACCOUNT, region: cfg.region },
  stage,
  rdsInstanceClass: cfg.rdsInstanceClass,
  multiAz: cfg.multiAz,
  desiredCount: cfg.desiredCount,
  tags: { Project: 'atlas-pars', Environment: stage, ManagedBy: 'cdk' },
});

app.synth();
