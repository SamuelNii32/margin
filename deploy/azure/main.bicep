targetScope = 'resourceGroup'

@description('Globally unique Azure App Service name for the Margin API.')
param apiAppName string

@description('Globally unique Azure Static Web Apps resource name.')
param frontendAppName string

@description('Azure region for the Linux App Service plan and deployment identity.')
param location string = resourceGroup().location

@description('Azure Static Web Apps supported region.')
param staticWebAppLocation string = 'eastus2'

@allowed([
  'B1'
  'B2'
  'B3'
])
@description('Paid Linux App Service SKU. B1 is the minimum selected tier because it supports Always On.')
param appServiceSku string = 'B1'

@allowed([
  'Free'
  'Standard'
])
@description('Static Web Apps tier. Free is sufficient for this private static frontend; Standard is paid and adds an SLA.')
param staticWebAppSku string = 'Free'

@description('GitHub organization or account that owns the deployment repository.')
param githubOwner string

@description('GitHub repository name, without the owner.')
param githubRepository string

@description('Protected GitHub environment used by the API deployment workflow.')
param githubEnvironment string = 'production'

var appServicePlanName = '${apiAppName}-plan'
var deploymentIdentityName = '${apiAppName}-github'
var websiteContributorRoleId = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'de139f84-1756-47ae-9be6-808fbbe84772')

resource appServicePlan 'Microsoft.Web/serverfarms@2022-09-01' = {
  name: appServicePlanName
  location: location
  kind: 'linux'
  sku: {
    name: appServiceSku
    tier: 'Basic'
    capacity: 1
  }
  properties: {
    reserved: true
  }
}

resource apiApp 'Microsoft.Web/sites@2022-09-01' = {
  name: apiAppName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    clientAffinityEnabled: false
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet Margin.Api.dll'
      alwaysOn: true
      ftpsState: 'Disabled'
      http20Enabled: true
      minTlsVersion: '1.2'
      healthCheckPath: '/api/health'
      numberOfWorkers: 1
    }
  }
}

resource frontendApp 'Microsoft.Web/staticSites@2025-03-01' = {
  name: frontendAppName
  location: staticWebAppLocation
  sku: {
    name: staticWebAppSku
    tier: staticWebAppSku
  }
  properties: {
    allowConfigFileUpdates: true
    publicNetworkAccess: 'Enabled'
    stagingEnvironmentPolicy: 'Disabled'
  }
}

resource apiSettings 'Microsoft.Web/sites/config@2022-09-01' = {
  parent: apiApp
  name: 'appsettings'
  properties: {
    ASPNETCORE_ENVIRONMENT: 'Production'
    AllowedHosts: apiApp.properties.defaultHostName
    Cors__Origins__0: 'https://${frontendApp.properties.defaultHostname}'
    DataProtection__KeysPath: '/home/data-protection-keys'
    Database__ApplyMigrationsOnStartup: 'false'
    WEBSITES_ENABLE_APP_SERVICE_STORAGE: 'true'
  }
}

resource deploymentIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: deploymentIdentityName
  location: location
}

resource githubFederation 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = {
  parent: deploymentIdentity
  name: 'github-${githubEnvironment}'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    audiences: [
      'api://AzureADTokenExchange'
    ]
    subject: 'repo:${githubOwner}/${githubRepository}:environment:${githubEnvironment}'
  }
}

resource apiDeploymentRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(apiApp.id, deploymentIdentity.id, websiteContributorRoleId)
  scope: apiApp
  properties: {
    principalId: deploymentIdentity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: websiteContributorRoleId
  }
}

output apiHostname string = apiApp.properties.defaultHostName
output frontendHostname string = frontendApp.properties.defaultHostname
output githubDeploymentClientId string = deploymentIdentity.properties.clientId
output tenantId string = tenant().tenantId
output subscriptionId string = subscription().subscriptionId
