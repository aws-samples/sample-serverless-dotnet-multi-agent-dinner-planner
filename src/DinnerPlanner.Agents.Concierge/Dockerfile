# Copyright Amazon.com, Inc. or its affiliates. All Rights Reserved.
# SPDX-License-Identifier: MIT-0

# Build context: src/
# The SDK runs natively on the build host and publishes for $TARGETARCH (arm64 for AgentCore Runtime)
# The floating tags pick up Microsoft's latest patched images
# nosemgrep: avoid-platform-with-from, dockerfile-source-not-pinned
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY DinnerPlanner.Agents.Shared/DinnerPlanner.Agents.Shared.csproj DinnerPlanner.Agents.Shared/
COPY DinnerPlanner.Agents.Concierge/DinnerPlanner.Agents.Concierge.csproj DinnerPlanner.Agents.Concierge/
RUN dotnet restore DinnerPlanner.Agents.Concierge/DinnerPlanner.Agents.Concierge.csproj -a $TARGETARCH
COPY . .
RUN dotnet publish DinnerPlanner.Agents.Concierge/DinnerPlanner.Agents.Concierge.csproj -a $TARGETARCH -c Release --no-restore -o /app

# checkov:skip=CKV_DOCKER_2: AgentCore Runtime checks health through /ping, not HEALTHCHECK
# nosemgrep: dockerfile-source-not-pinned
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "DinnerPlanner.Agents.Concierge.dll"]
