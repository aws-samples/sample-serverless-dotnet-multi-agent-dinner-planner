#!/usr/bin/env pwsh
#Requires -Version 7.4
# Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
# SPDX-License-Identifier: MIT-0

# Deletes the dinner planner stack and everything in it. Asks for confirmation; pass -Confirm:$false to skip.
# Deletes the CloudFormation stack directly, because `cdk destroy` would synthesize and bundle the app first.
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$stack = 'DinnerPlannerStack'

if (-not $PSCmdlet.ShouldProcess($stack, 'Delete the stack, its tables, user pool and web app'))
{
    exit 0
}

# CloudFormation only deletes empty buckets.
$bucket = aws cloudformation describe-stacks --stack-name $stack --output text `
    --query "Stacks[0].Outputs[?OutputKey=='WebAppBucketName'].OutputValue"
aws s3 rm "s3://$bucket" --recursive --only-show-errors

aws cloudformation delete-stack --stack-name $stack
Write-Output "Deleting $stack. This takes a few minutes."
aws cloudformation wait stack-delete-complete --stack-name $stack
