using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Service Broker in the SQL Server administration tab: message types, contracts, queues, services and routes of a
/// database, a message sent from one service to another and the messages waiting in a queue, and the broker of the
/// database switched on or off.
/// </summary>
public static partial class MsCategories
{
    /// <summary>Message types, contracts and services the server makes itself (their names are URLs of Microsoft's schemas).</summary>
    private const string NotSystem = "NOT LIKE 'http://schemas.microsoft.com/SQL/%'";

    private const string MessageTypes = $"SELECT name FROM sys.service_message_types WHERE name {NotSystem} ORDER BY name";

    private const string Contracts = $"SELECT name FROM sys.service_contracts WHERE name {NotSystem} ORDER BY name";

    private static IEnumerable<MsCategory> Broker() =>
    [
        new("broker-message-types", true, $"""
            SELECT name, validation_desc AS validation, ISNULL(USER_NAME(principal_id), '') AS owner
            FROM sys.service_message_types WHERE name {NotSystem} AND name <> 'DEFAULT' ORDER BY name
            """)
        {
            New = _ => Task.FromResult(MessageType()),
            Actions = [Drop with { Run = (_, r) => [$"DROP MESSAGE TYPE {Q(r.Name)};"] }],
        },
        new("broker-contracts", true, $"""
            SELECT c.name, ISNULL((SELECT STRING_AGG(CONCAT(m.name, ' SENT BY ', CASE WHEN u.is_sent_by_initiator = 1 AND u.is_sent_by_target = 1 THEN 'ANY'
                WHEN u.is_sent_by_initiator = 1 THEN 'INITIATOR' ELSE 'TARGET' END), ', ')
              FROM sys.service_contract_message_usages u JOIN sys.service_message_types m ON m.message_type_id = u.message_type_id
              WHERE u.service_contract_id = c.service_contract_id), '') AS messages
            FROM sys.service_contracts c WHERE c.name {NotSystem} AND c.name <> 'DEFAULT' ORDER BY c.name
            """)
        {
            New = Contract,
            Actions = [Drop with { Run = (_, r) => [$"DROP CONTRACT {Q(r.Name)};"] }],
        },
        new("broker-queues", true, """
            SELECT CONCAT(SCHEMA_NAME(q.schema_id), '.', q.name) AS name, CASE q.is_receive_enabled WHEN 1 THEN 'RECEIVE ON' ELSE 'RECEIVE OFF' END AS status,
              CASE q.is_retention_enabled WHEN 1 THEN 'RETENTION' ELSE '' END AS retention,
              CASE WHEN q.is_activation_enabled = 1 THEN CONCAT('ACTIVATION ', q.activation_procedure, ' x', q.max_readers) ELSE '' END AS activation
            FROM sys.service_queues q WHERE q.is_ms_shipped = 0 ORDER BY 1
            """)
        {
            New = Queue,
            Actions =
            [
                new("Ms.A.Messages")
                {
                    Query = (_, r) => $"""
                        SELECT TOP (200) message_enqueue_time AS enqueued, service_name, service_contract_name AS contract, message_type_name AS message_type,
                          CAST(message_body AS nvarchar(max)) AS body, conversation_handle FROM {Qualified(r.Name)} ORDER BY queuing_order;
                        """,
                },
                new("Design.Action.enable") { When = r => Is(r, "status", "RECEIVE OFF"), Run = (_, r) => [$"ALTER QUEUE {Qualified(r.Name)} WITH STATUS = ON;"] },
                new("Design.Action.disable") { When = r => Is(r, "status", "RECEIVE ON"), Run = (_, r) => [$"ALTER QUEUE {Qualified(r.Name)} WITH STATUS = OFF;"] },
                Drop with { Run = (_, r) => [$"DROP QUEUE {Qualified(r.Name)};"] },
            ],
        },
        new("broker-services", true, $"""
            SELECT s.name, CONCAT(SCHEMA_NAME(q.schema_id), '.', q.name) AS queue,
              ISNULL((SELECT STRING_AGG(c.name, ', ') FROM sys.service_contract_usages u JOIN sys.service_contracts c ON c.service_contract_id = u.service_contract_id
                WHERE u.service_id = s.service_id), '') AS contracts,
              (SELECT CASE is_broker_enabled WHEN 1 THEN 'BROKER ON' ELSE 'BROKER OFF' END FROM sys.databases WHERE database_id = DB_ID()) AS broker
            FROM sys.services s JOIN sys.service_queues q ON q.object_id = s.service_queue_id WHERE s.name {NotSystem} ORDER BY s.name
            """)
        {
            New = Service,
            Actions =
            [
                new("Ms.A.SendMessage") { Form = SendMessage },
                Drop with { Run = (_, r) => [$"DROP SERVICE {Q(r.Name)};"] },
            ],
            Tools = [new MsTool("Ms.A.Broker") { Form = vm => Task.FromResult(BrokerSwitch(vm)) }],
        },
        new("broker-routes", true, """
            SELECT name, ISNULL(remote_service_name, '') AS service, address, ISNULL(broker_instance, '') AS broker_instance,
              ISNULL(CONVERT(varchar(19), lifetime, 120), '') AS expires
            FROM sys.routes WHERE name <> 'AutoCreatedLocal' ORDER BY name
            """)
        {
            New = _ => Task.FromResult(Route()),
            Actions = [Drop with { Run = (_, r) => [$"DROP ROUTE {Q(r.Name)};"] }],
        },
    ];

    private static MsTask MessageType() =>
        new(string.Empty, null, t => t["name"].Length == 0 ? [] : [$"CREATE MESSAGE TYPE {Q(t["name"])} VALIDATION = {t["validation"]};"],
            Text("name", "DataSource.Name"), Choice("validation", "VALIDATION", ["NONE", "WELL_FORMED_XML", "EMPTY"]));

    private static async Task<MsTask> Contract(MsAdminViewModel vm)
    {
        var types = await vm.NamesAsync(MessageTypes).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            var used = t.Ticked("messages").Select(m => $"{Q(m.Name)} SENT BY {t["sent_by"]}").ToList();
            return t["name"].Length == 0 || used.Count == 0 ? [] : [$"CREATE CONTRACT {Q(t["name"])} ({string.Join(", ", used)});"];
        },
        Text("name", "DataSource.Name"), Items("messages", "MESSAGE TYPE", types), Choice("sent_by", "SENT BY", ["ANY", "INITIATOR", "TARGET"]));
    }

    private static async Task<MsTask> Queue(MsAdminViewModel vm)
    {
        var procedures = await vm.NamesAsync("SELECT CONCAT(SCHEMA_NAME(schema_id), '.', name) FROM sys.procedures WHERE is_ms_shipped = 0 ORDER BY 1").ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var activation = t["procedure"].Length > 0
                ? $", ACTIVATION (STATUS = ON, PROCEDURE_NAME = {Qualified(t["procedure"])}, MAX_QUEUE_READERS = {Number(t["readers"], 1)}, EXECUTE AS {t["execute_as"]})"
                : string.Empty;
            return [$"CREATE QUEUE {Qualified(t["name"])} WITH STATUS = {OnOff(t.On("status"))}, RETENTION = {OnOff(t.On("retention"))}{activation};"];
        },
        Text("name", "DataSource.Name"),
        Check("status", "STATUS", true),
        Check("retention", "RETENTION"),
        Choice("procedure", "PROCEDURE_NAME", ["", .. procedures]),
        Text("readers", "MAX_QUEUE_READERS", "1").When(t => t["procedure"].Length > 0),
        Choice("execute_as", "EXECUTE AS", ["SELF", "OWNER"]).When(t => t["procedure"].Length > 0));
    }

    private static async Task<MsTask> Service(MsAdminViewModel vm)
    {
        var queues = await vm.NamesAsync("SELECT CONCAT(SCHEMA_NAME(schema_id), '.', name) FROM sys.service_queues WHERE is_ms_shipped = 0 ORDER BY 1").ConfigureAwait(true);
        var contracts = await vm.NamesAsync(Contracts).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            var used = t.Ticked("contracts").Select(c => Q(c.Name)).ToList();
            return t["name"].Length == 0 || t["queue"].Length == 0 ? []
                : [$"CREATE SERVICE {Q(t["name"])} ON QUEUE {Qualified(t["queue"])}{(used.Count > 0 ? $" ({string.Join(", ", used)})" : string.Empty)};"];
        },
        Text("name", "DataSource.Name"), Choice("queue", "ON QUEUE", queues), Items("contracts", "CONTRACT", contracts));
    }

    /// <summary>Begins a conversation from the selected service and sends one message on it.</summary>
    private static async Task<MsTask> SendMessage(MsAdminViewModel vm, MsRow row)
    {
        var services = await vm.NamesAsync($"SELECT name FROM sys.services WHERE name {NotSystem} ORDER BY name").ConfigureAwait(true);
        var contracts = await vm.NamesAsync(Contracts).ConfigureAwait(true);
        var types = await vm.NamesAsync(MessageTypes).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => t["to"].Length == 0 ? [] :
            [
                $"""
                DECLARE @dialog uniqueidentifier;
                BEGIN DIALOG CONVERSATION @dialog FROM SERVICE {Q(row.Name)} TO SERVICE {S(t["to"])} ON CONTRACT {Q(t["contract"])} WITH ENCRYPTION = {OnOff(t.On("encryption"))};
                SEND ON CONVERSATION @dialog MESSAGE TYPE {Q(t["type"])} ({S(t["body"])});
                """,
            ],
            Choice("to", "TO SERVICE", services), Choice("contract", "ON CONTRACT", contracts, "DEFAULT"), Choice("type", "MESSAGE TYPE", types, "DEFAULT"),
            Lines("body", "Ms.F.Body"), Check("encryption", "ENCRYPTION"));
    }

    /// <summary>Switches the database's broker on or off, or gives it a new identity.</summary>
    private static MsTask BrokerSwitch(MsAdminViewModel vm) =>
        new(string.Empty, "master", t => [$"ALTER DATABASE {Q(vm.Database!)} SET {t["state"]} WITH ROLLBACK IMMEDIATE;"],
            Choice("state", "SET", ["ENABLE_BROKER", "DISABLE_BROKER", "NEW_BROKER", "ERROR_BROKER_CONVERSATIONS"]));

    private static MsTask Route() =>
        new(string.Empty, null, t =>
        {
            if (t["name"].Length == 0 || t["address"].Length == 0)
            {
                return [];
            }

            List<string> clauses = [];
            if (t["service"].Length > 0)
            {
                clauses.Add($"SERVICE_NAME = {S(t["service"])}");
            }

            if (t["instance"].Length > 0)
            {
                clauses.Add($"BROKER_INSTANCE = {S(t["instance"])}");
            }

            if (t["lifetime"].Length > 0)
            {
                clauses.Add($"LIFETIME = {Number(t["lifetime"], 0)}");
            }

            clauses.Add($"ADDRESS = {S(t["address"])}");
            return [$"CREATE ROUTE {Q(t["name"])} WITH {string.Join(", ", clauses)};"];
        },
        Text("name", "DataSource.Name"), Text("service", "SERVICE_NAME"), Text("instance", "BROKER_INSTANCE"), Text("address", "ADDRESS", "LOCAL"), Text("lifetime", "LIFETIME"));
}
