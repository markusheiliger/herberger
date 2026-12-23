// A Herberger Platform stamp on Azure: its resource group rg-herberger-<name> and everything in it
// (stamp.bicep). Deployed at subscription scope by the Platform's deploy action; deploying again
// updates the stamp and reinstalls it with the given image.
targetScope = 'subscription'

@description('The stamp: name, kind (preview or production), location, vmSize, clubName, firstAdministratorEmail, smtp, pr.')
param stamp object

@description('The Platform image: url of the build artifact (zip with platform-image.tar.gz) and the tag it gets.')
param image object

@secure()
@description('Token that can download the image artifact; it expires with the deploying job.')
param imageToken string

@secure()
param smtpPassword string = ''

@secure()
param mailPassword string = ''

@description('Changes on every deployment so the stamp is installed again.')
param deployment string

resource group 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-herberger-${stamp.name}'
  location: stamp.location
  tags: union({
    'herberger-stamp': stamp.name
    'herberger-kind': stamp.kind
  }, contains(stamp, 'pr') ? { 'herberger-pr': string(stamp.pr) } : {})
}

module resources 'stamp.bicep' = {
  name: 'stamp'
  scope: group
  params: {
    stamp: stamp
    image: image
    imageToken: imageToken
    smtpPassword: smtpPassword
    mailPassword: mailPassword
    deployment: deployment
  }
}

output fqdn string = resources.outputs.fqdn
