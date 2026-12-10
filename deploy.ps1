#!/usr/bin/env pwsh
#Requires -Version 7.4
# Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
# SPDX-License-Identifier: MIT-0

# Deploys the dinner planner stack, then uploads the web app. Extra arguments are passed to `cdk deploy`.
param(
    [Parameter(Mandatory)] [string] $Email,
    [Parameter(ValueFromRemainingArguments)] [string[]] $CdkArgs = @()
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$publish = Join-Path $PSScriptRoot 'publish'

dotnet publish (Join-Path $PSScriptRoot 'src/DinnerPlanner.WebApp') -c Release -o (Join-Path $publish 'webapp')

Push-Location (Join-Path $PSScriptRoot 'cdk')
try
{
    # The CLI must be at least as new as Amazon.CDK.Lib, so use the latest rather than an installed one.
    # bootstrap synthesizes the app to find the account and Region, so it needs the context too.
    npx --yes aws-cdk@latest bootstrap -c "email=$Email" @CdkArgs
    npx --yes aws-cdk@latest deploy --require-approval never --outputs-file (Join-Path $publish 'outputs.json') -c "email=$Email" @CdkArgs
}
finally
{
    Pop-Location
}

$outputs = (Get-Content (Join-Path $publish 'outputs.json') -Raw | ConvertFrom-Json).DinnerPlannerStack
$wwwroot = Join-Path $publish 'webapp/wwwroot'
$bucket = "s3://$($outputs.WebAppBucketName)"
Set-Content (Join-Path $wwwroot 'config.json') $outputs.WebAppConfig -NoNewline

# Browsers only compile WebAssembly served as application/wasm, so .wasm files get an explicit content type.
# Precompressed .br and .gz copies aren't needed; CloudFront compresses on the fly.
aws s3 sync $wwwroot $bucket --delete --exclude '*.wasm' --exclude '*.br' --exclude '*.gz'
aws s3 sync $wwwroot $bucket --delete --exclude '*' --include '*.wasm' --content-type application/wasm
aws cloudfront create-invalidation --distribution-id $outputs.WebAppDistributionId --paths '/*' --output text | Out-Null

Write-Output "Done. Open $($outputs.WebAppUrl)"
