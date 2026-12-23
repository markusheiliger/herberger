// One Herberger Platform stamp's resources in its resource group: an Ubuntu VM that runs the
// stamp's Docker Compose project (../workload), a static public IP with an Azure DNS name, and a
// network that only lets HTTP and HTTPS in. The Custom Script extension installs or updates the
// workload on every deployment: it writes the Compose files, operator.env and secrets, and runs
// ../workload/install.sh, which downloads the tested Platform image. Deployed by main.bicep.

@description('The stamp: name, kind, location, vmSize, clubName, firstAdministratorEmail, smtp.')
param stamp object

@description('The Platform image: url of the build artifact (zip with platform-image.tar.gz) and the tag it gets.')
param image object

@secure()
@description('Token that can download the image artifact; it expires with the deploying job.')
param imageToken string

@secure()
param smtpPassword string = ''

@secure()
@description('Previews only: password of the Mailpit UI under /mail/. Empty means the UI is not served.')
param mailPassword string = ''

@description('Changes on every deployment so the extension installs again.')
param deployment string

@description('Azure requires a public key for Linux VMs. Its private key was discarded, and the network keeps SSH closed.')
param sshPublicKey string = 'ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABgQC4BKhzBr0zoszUYTXcIzJsjzZW/6BEQ8nfo9FM5vVTXkG3n2meF/0vCKLc905tpMGYH/rbmj5t0yuyIMVt14LkdDR7yObuJ9oVX3CGb7iEoON+Vy8gq2eouot2sXEWqTDIcS16+oHMAUwAPOCES2gfLDQSu7Qx1p5AFZfwknZAh1AmV/ShBB+bhFWsfzRLHPd9OKmASOo2afPng9uV1Ce4VFjrExx0YFyiSBbHx9EsNyV5X4b/Vlp3DeJfPObnQigUJtTJFXXwtM4x5NQKylBUVxCBZ/wM91y6h6/KOnfJx/zzzKzJjjqIHkmOiJeuKEOlhDj9SProHrZWRNl5KSr4jcdkuJK840Ivw7ht3eblcERJihejp0JSibSMyYHWIx4L+Zd0HoxE9pAmfqXWEFMNSc8QmFYmy5bdI9YhKpSooPh8ogcFYd5RQPaHnKT2puP/jK4pIZMhpeIQz0g8K67bTUby83ioD17T8txFQ6PsIta/EZ8Qsc+B9hwDKeviRc8= herberger-stamp-no-private-key'

@description('Admin user Azure requires for Linux VMs; it can only sign in with sshPublicKey.')
param adminUsername string = 'herberger'

param diskSizeGB int = 64

var name = stamp.name
var location = stamp.location
var preview = stamp.kind == 'preview'
var vmName = 'vm-herberger-${name}'

resource nsg 'Microsoft.Network/networkSecurityGroups@2023-11-01' = {
  name: 'nsg-herberger-${name}'
  location: location
  properties: {
    securityRules: [
      {
        name: 'allow-http'
        properties: {
          priority: 100
          direction: 'Inbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: 'Internet'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '80'
        }
      }
      {
        name: 'allow-https'
        properties: {
          priority: 110
          direction: 'Inbound'
          access: 'Allow'
          protocol: 'Tcp'
          sourceAddressPrefix: 'Internet'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '443'
        }
      }
    ]
  }
}

resource vnet 'Microsoft.Network/virtualNetworks@2023-11-01' = {
  name: 'vnet-herberger-${name}'
  location: location
  properties: {
    addressSpace: {
      addressPrefixes: ['10.0.0.0/24']
    }
    subnets: [
      {
        name: 'stamp'
        properties: {
          addressPrefix: '10.0.0.0/24'
          networkSecurityGroup: {
            id: nsg.id
          }
        }
      }
    ]
  }
}

resource publicIp 'Microsoft.Network/publicIPAddresses@2023-11-01' = {
  name: 'pip-herberger-${name}'
  location: location
  sku: {
    name: 'Standard'
  }
  properties: {
    publicIPAllocationMethod: 'Static'
    dnsSettings: {
      domainNameLabel: 'herberger-${name}-${substring(uniqueString(resourceGroup().id), 0, 6)}'
    }
  }
}

resource nic 'Microsoft.Network/networkInterfaces@2023-11-01' = {
  name: 'nic-herberger-${name}'
  location: location
  properties: {
    ipConfigurations: [
      {
        name: 'primary'
        properties: {
          subnet: {
            id: vnet.properties.subnets[0].id
          }
          privateIPAllocationMethod: 'Dynamic'
          publicIPAddress: {
            id: publicIp.id
          }
        }
      }
    ]
  }
}

// customData can't change after the VM exists: changing cloud-init.yaml only affects new stamps.
resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
  name: vmName
  location: location
  properties: {
    hardwareProfile: {
      vmSize: stamp.vmSize
    }
    osProfile: {
      computerName: vmName
      adminUsername: adminUsername
      customData: base64(loadTextContent('cloud-init.yaml'))
      linuxConfiguration: {
        disablePasswordAuthentication: true
        ssh: {
          publicKeys: [
            {
              path: '/home/${adminUsername}/.ssh/authorized_keys'
              keyData: sshPublicKey
            }
          ]
        }
      }
    }
    storageProfile: {
      imageReference: {
        publisher: 'Canonical'
        offer: 'ubuntu-24_04-lts'
        sku: 'server'
        version: 'latest'
      }
      osDisk: {
        createOption: 'FromImage'
        diskSizeGB: diskSizeGB
        deleteOption: 'Delete'
        managedDisk: {
          storageAccountType: 'StandardSSD_LRS'
        }
      }
    }
    networkProfile: {
      networkInterfaces: [
        {
          id: nic.id
        }
      ]
    }
  }
}

var host = publicIp.properties.dnsSettings.fqdn

// Single-quoted values; resolve.py rejects quotes and line breaks in stamp settings.
var operatorEnv = {
  HERBERGER_STAMP: name
  HERBERGER_PUBLIC_HOST: host
  HERBERGER_PUBLIC_BASE_URL: 'https://${host}'
  HERBERGER_CLUB_NAME: stamp.clubName
  HERBERGER_FIRST_ADMINISTRATOR_EMAIL: stamp.firstAdministratorEmail
  HERBERGER_SMTP_HOST: stamp.smtp.host
  HERBERGER_SMTP_PORT: string(stamp.smtp.?port ?? 587)
  HERBERGER_SMTP_USERNAME: stamp.smtp.?username ?? ''
  HERBERGER_SMTP_FROM: stamp.smtp.from
  HERBERGER_SMTP_USE_STARTTLS: toLower(string(stamp.smtp.?useStartTls ?? true))
  HERBERGER_PLATFORM_IMAGE: 'herberger-platform:${image.tag}'
}

var files = union({
  'compose.yaml': loadTextContent('../workload/compose.yaml')
  'compose.caddy.yaml': loadTextContent('../workload/compose.caddy.yaml')
  Caddyfile: loadTextContent('../workload/Caddyfile')
  'install.sh': loadTextContent('../workload/install.sh')
  'operator.env': join(map(items(operatorEnv), entry => '${entry.key}=\'${entry.value}\''), '\n')
  smtp_password: smtpPassword
}, preview ? {
  'compose.preview.yaml': loadTextContent('../workload/compose.preview.yaml')
  mail_password: mailPassword
} : {})

var script = join(flatten([
  [
    '#!/bin/bash'
    'set -euo pipefail'
    'bundle="$(mktemp -d)"'
    'trap \'rm -rf "$bundle"\' EXIT'
  ]
  map(items(files), file => 'echo \'${base64(file.value)}\' | base64 -d | tr -d \'\\r\' > "$bundle/${file.key}"')
  [
    'HERBERGER_IMAGE_TOKEN=\'${imageToken}\' bash "$bundle/install.sh" \'${image.url}\''
  ]
]), '\n')

resource install 'Microsoft.Compute/virtualMachines/extensions@2024-07-01' = {
  parent: vm
  name: 'install-stamp'
  location: location
  properties: {
    publisher: 'Microsoft.Azure.Extensions'
    type: 'CustomScript'
    typeHandlerVersion: '2.1'
    autoUpgradeMinorVersion: true
    forceUpdateTag: deployment
    protectedSettings: {
      script: base64(script)
    }
  }
}

output fqdn string = host
