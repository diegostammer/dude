using System.Text.Json.Nodes;

namespace Dude.Core.CloudServices;

/// <summary>An Azure SQL Database (and its logical server) to deploy.</summary>
public sealed record AzureSqlDatabasePlan(string Server, string AdminLogin, string Password, string Database, string Location)
{
    /// <summary>The service objective: Basic, S0…S12, P1…P15, GP_Gen5_2, GP_S_Gen5_1, BC_Gen5_2, HS_Gen5_2, …</summary>
    public string Sku { get; init; } = "GP_S_Gen5_1";

    /// <summary>Let Azure services reach the server (the 0.0.0.0 rule).</summary>
    public bool AllowAzureServices { get; init; } = true;

    /// <summary>A client address to let in (a firewall rule), or null.</summary>
    public string? ClientIp { get; init; }
}

/// <summary>A SQL Server on an Azure virtual machine to deploy.</summary>
public sealed record AzureSqlVmPlan(string Name, string AdminUser, string AdminPassword, string Location)
{
    public string Size { get; init; } = "Standard_D2s_v5";

    /// <summary>The Azure Marketplace offer of the SQL Server image (publisher MicrosoftSQLServer).</summary>
    public string Offer { get; init; } = "sql2022-ws2022";

    /// <summary>The image's edition: sqldev-gen2 (Developer), express-gen2, standard-gen2, enterprise-gen2.</summary>
    public string ImageSku { get; init; } = "sqldev-gen2";

    /// <summary>The SQL login created on the server (SQL Server authentication).</summary>
    public string SqlLogin { get; init; } = "sqladmin";

    public string SqlPassword { get; init; } = string.Empty;

    /// <summary>The client address allowed to reach port 1433 (the network security group), "*" for any.</summary>
    public string ClientIp { get; init; } = "*";
}

/// <summary>ARM templates (JSON) of the deployment wizards, written from the public ARM template reference.</summary>
public static class ArmTemplates
{
    public const string Schema = "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#";

    /// <summary>The tier of an Azure SQL service objective.</summary>
    public static string Tier(string sku) => (sku ?? string.Empty) switch
    {
        "Basic" => "Basic",
        var s when s.StartsWith("GP_", StringComparison.Ordinal) => "GeneralPurpose",
        var s when s.StartsWith("BC_", StringComparison.Ordinal) => "BusinessCritical",
        var s when s.StartsWith("HS_", StringComparison.Ordinal) => "Hyperscale",
        var s when s.StartsWith('S') => "Standard",
        var s when s.StartsWith('P') => "Premium",
        _ => "GeneralPurpose",
    };

    /// <summary>The template and parameters of an Azure SQL logical server with one database (and its firewall rules).</summary>
    public static (JsonObject Template, JsonObject Parameters) AzureSqlDatabase(AzureSqlDatabasePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var server = "[parameters('serverName')]";
        var resources = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "Microsoft.Sql/servers", ["apiVersion"] = ArmClient.SqlApi, ["name"] = server, ["location"] = "[parameters('location')]",
                ["properties"] = new JsonObject
                {
                    ["administratorLogin"] = "[parameters('adminLogin')]", ["administratorLoginPassword"] = "[parameters('adminPassword')]",
                    ["minimalTlsVersion"] = "1.2", ["publicNetworkAccess"] = "Enabled",
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.Sql/servers/databases", ["apiVersion"] = ArmClient.SqlApi, ["name"] = "[format('{0}/{1}', parameters('serverName'), parameters('databaseName'))]",
                ["location"] = "[parameters('location')]",
                ["sku"] = new JsonObject { ["name"] = "[parameters('sku')]", ["tier"] = Tier(plan.Sku) },
                ["dependsOn"] = new JsonArray("[resourceId('Microsoft.Sql/servers', parameters('serverName'))]"),
            },
        };
        if (plan.AllowAzureServices)
        {
            resources.Add(Rule("AllowAllWindowsAzureIps", "0.0.0.0"));
        }

        if (plan.ClientIp is { Length: > 0 } ip)
        {
            resources.Add(Rule("DUDE-client", ip));
        }

        var template = new JsonObject
        {
            ["$schema"] = Schema,
            ["contentVersion"] = "1.0.0.0",
            ["parameters"] = new JsonObject
            {
                ["serverName"] = Parameter("string"),
                ["adminLogin"] = Parameter("string"),
                ["adminPassword"] = Parameter("securestring"),
                ["databaseName"] = Parameter("string"),
                ["location"] = Parameter("string"),
                ["sku"] = Parameter("string"),
            },
            ["resources"] = resources,
            ["outputs"] = new JsonObject
            {
                ["host"] = new JsonObject { ["type"] = "string", ["value"] = "[reference(resourceId('Microsoft.Sql/servers', parameters('serverName'))).fullyQualifiedDomainName]" },
            },
        };
        return (template, Values(new Dictionary<string, string>
        {
            ["serverName"] = plan.Server,
            ["adminLogin"] = plan.AdminLogin,
            ["adminPassword"] = plan.Password,
            ["databaseName"] = plan.Database,
            ["location"] = plan.Location,
            ["sku"] = plan.Sku,
        }));

        static JsonObject Rule(string name, string ip) => new()
        {
            ["type"] = "Microsoft.Sql/servers/firewallRules",
            ["apiVersion"] = ArmClient.SqlApi,
            ["name"] = $"[format('{{0}}/{name}', parameters('serverName'))]",
            ["properties"] = new JsonObject { ["startIpAddress"] = ip, ["endIpAddress"] = ip },
            ["dependsOn"] = new JsonArray("[resourceId('Microsoft.Sql/servers', parameters('serverName'))]"),
        };
    }

    /// <summary>The template and parameters of a SQL Server virtual machine: network, public address, the VM and its SQL IaaS registration.</summary>
    public static (JsonObject Template, JsonObject Parameters) AzureSqlVm(AzureSqlVmPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        static string Id(string type, string suffix) => $"[resourceId('{type}', concat(parameters('vmName'), '{suffix}'))]";
        static string Name(string suffix) => $"[concat(parameters('vmName'), '{suffix}')]";
        var location = "[parameters('location')]";
        var resources = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "Microsoft.Network/publicIPAddresses", ["apiVersion"] = "2023-09-01", ["name"] = Name("-ip"), ["location"] = location,
                ["sku"] = new JsonObject { ["name"] = "Standard" },
                ["properties"] = new JsonObject
                {
                    ["publicIPAllocationMethod"] = "Static",
                    ["dnsSettings"] = new JsonObject { ["domainNameLabel"] = "[toLower(parameters('vmName'))]" },
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.Network/networkSecurityGroups", ["apiVersion"] = "2023-09-01", ["name"] = Name("-nsg"), ["location"] = location,
                ["properties"] = new JsonObject
                {
                    ["securityRules"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "sql", ["properties"] = new JsonObject
                        {
                            ["priority"] = 1000, ["access"] = "Allow", ["direction"] = "Inbound", ["protocol"] = "Tcp",
                            ["sourceAddressPrefix"] = "[parameters('clientIp')]", ["sourcePortRange"] = "*",
                            ["destinationAddressPrefix"] = "*", ["destinationPortRange"] = "1433",
                        },
                    }),
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.Network/virtualNetworks", ["apiVersion"] = "2023-09-01", ["name"] = Name("-vnet"), ["location"] = location,
                ["properties"] = new JsonObject
                {
                    ["addressSpace"] = new JsonObject { ["addressPrefixes"] = new JsonArray("10.10.0.0/16") },
                    ["subnets"] = new JsonArray(new JsonObject { ["name"] = "default", ["properties"] = new JsonObject { ["addressPrefix"] = "10.10.0.0/24" } }),
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.Network/networkInterfaces", ["apiVersion"] = "2023-09-01", ["name"] = Name("-nic"), ["location"] = location,
                ["dependsOn"] = new JsonArray(Id("Microsoft.Network/publicIPAddresses", "-ip"), Id("Microsoft.Network/virtualNetworks", "-vnet"), Id("Microsoft.Network/networkSecurityGroups", "-nsg")),
                ["properties"] = new JsonObject
                {
                    ["networkSecurityGroup"] = new JsonObject { ["id"] = Id("Microsoft.Network/networkSecurityGroups", "-nsg") },
                    ["ipConfigurations"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "ipconfig1",
                        ["properties"] = new JsonObject
                        {
                            ["subnet"] = new JsonObject { ["id"] = "[resourceId('Microsoft.Network/virtualNetworks/subnets', concat(parameters('vmName'), '-vnet'), 'default')]" },
                            ["publicIPAddress"] = new JsonObject { ["id"] = Id("Microsoft.Network/publicIPAddresses", "-ip") },
                        },
                    }),
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.Compute/virtualMachines", ["apiVersion"] = "2024-03-01", ["name"] = "[parameters('vmName')]", ["location"] = location,
                ["dependsOn"] = new JsonArray(Id("Microsoft.Network/networkInterfaces", "-nic")),
                ["properties"] = new JsonObject
                {
                    ["hardwareProfile"] = new JsonObject { ["vmSize"] = "[parameters('vmSize')]" },
                    ["osProfile"] = new JsonObject
                    {
                        ["computerName"] = "[take(parameters('vmName'), 15)]", ["adminUsername"] = "[parameters('adminUser')]", ["adminPassword"] = "[parameters('adminPassword')]",
                    },
                    ["storageProfile"] = new JsonObject
                    {
                        ["imageReference"] = new JsonObject { ["publisher"] = "MicrosoftSQLServer", ["offer"] = "[parameters('offer')]", ["sku"] = "[parameters('imageSku')]", ["version"] = "latest" },
                        ["osDisk"] = new JsonObject { ["createOption"] = "FromImage", ["managedDisk"] = new JsonObject { ["storageAccountType"] = "Premium_LRS" } },
                    },
                    ["networkProfile"] = new JsonObject { ["networkInterfaces"] = new JsonArray(new JsonObject { ["id"] = Id("Microsoft.Network/networkInterfaces", "-nic") }) },
                },
            },
            new JsonObject
            {
                ["type"] = "Microsoft.SqlVirtualMachine/sqlVirtualMachines", ["apiVersion"] = "2022-02-01", ["name"] = "[parameters('vmName')]", ["location"] = location,
                ["dependsOn"] = new JsonArray("[resourceId('Microsoft.Compute/virtualMachines', parameters('vmName'))]"),
                ["properties"] = new JsonObject
                {
                    ["virtualMachineResourceId"] = "[resourceId('Microsoft.Compute/virtualMachines', parameters('vmName'))]",
                    ["sqlManagement"] = "Full", ["sqlServerLicenseType"] = "PAYG",
                    ["serverConfigurationsManagementSettings"] = new JsonObject
                    {
                        ["sqlConnectivityUpdateSettings"] = new JsonObject
                        {
                            ["connectivityType"] = "PUBLIC", ["port"] = 1433,
                            ["sqlAuthUpdateUserName"] = "[parameters('sqlLogin')]", ["sqlAuthUpdatePassword"] = "[parameters('sqlPassword')]",
                        },
                    },
                },
            },
        };
        var template = new JsonObject
        {
            ["$schema"] = Schema,
            ["contentVersion"] = "1.0.0.0",
            ["parameters"] = new JsonObject
            {
                ["vmName"] = Parameter("string"),
                ["adminUser"] = Parameter("string"),
                ["adminPassword"] = Parameter("securestring"),
                ["location"] = Parameter("string"),
                ["vmSize"] = Parameter("string"),
                ["offer"] = Parameter("string"),
                ["imageSku"] = Parameter("string"),
                ["sqlLogin"] = Parameter("string"),
                ["sqlPassword"] = Parameter("securestring"),
                ["clientIp"] = Parameter("string"),
            },
            ["resources"] = resources,
            ["outputs"] = new JsonObject
            {
                ["host"] = new JsonObject { ["type"] = "string", ["value"] = "[reference(resourceId('Microsoft.Network/publicIPAddresses', concat(parameters('vmName'), '-ip'))).dnsSettings.fqdn]" },
            },
        };
        return (template, Values(new Dictionary<string, string>
        {
            ["vmName"] = plan.Name,
            ["adminUser"] = plan.AdminUser,
            ["adminPassword"] = plan.AdminPassword,
            ["location"] = plan.Location,
            ["vmSize"] = plan.Size,
            ["offer"] = plan.Offer,
            ["imageSku"] = plan.ImageSku,
            ["sqlLogin"] = plan.SqlLogin,
            ["sqlPassword"] = plan.SqlPassword,
            ["clientIp"] = plan.ClientIp,
        }));
    }

    private static JsonObject Parameter(string type) => new() { ["type"] = type };

    private static JsonObject Values(Dictionary<string, string> values) =>
        new([.. values.Select(v => KeyValuePair.Create(v.Key, (JsonNode?)new JsonObject { ["value"] = v.Value }))]);
}
