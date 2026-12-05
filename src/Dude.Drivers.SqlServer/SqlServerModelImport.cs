using System.Text;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Reverse engineering: T-SQL scripts read with Microsoft's T-SQL parser (ScriptDom) into a model, and live tables,
/// views, routines, sequences and synonyms read through the definitions the explorer builds from the catalog.
/// </summary>
public sealed partial class SqlServerModelSql
{
    public DataModel ImportScript(string script, string defaultSchema)
    {
        ArgumentNullException.ThrowIfNull(script);
        using var reader = new StringReader(script);
        var fragment = (TSqlScript)new TSql170Parser(true).Parse(reader, out var errors);
        if (errors.Count > 0)
        {
            throw new InvalidDataException($"Line {errors[0].Line}: {errors[0].Message}");
        }

        var import = new Importer(new DataModel { Engine = SqlServerUrl.DriverId, Name = "import" }, defaultSchema);
        foreach (var statement in fragment.Batches.SelectMany(b => b.Statements))
        {
            import.Read(statement);
        }

        import.Finish();
        return import.Model;
    }

    /// <summary>Reads a table through the CREATE TABLE the explorer builds from the catalog; null when it does not exist.</summary>
    public async Task<ModelTable?> ReadTableAsync(IDbSession session, string schema, string table, CancellationToken cancellationToken = default)
    {
        var holder = new DbObject(ObjectKind.Schema, schema);
        var node = holder.Add(new DbObject(ObjectKind.Table, table));
        var ddl = await ((ISchemaInspector)session).GetDefinitionAsync(node, cancellationToken).ConfigureAwait(false);
        return ddl is null ? null : ImportScript(ddl, schema).AllTables().Select(t => t.Table).FirstOrDefault();
    }

    /// <summary>A history table comes with its system-versioned table; a ledger's view and history belong to the ledger, which the model does not keep.</summary>
    public bool Importable(DbObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Properties.GetValueOrDefault("temporal_type") != "HISTORY_TABLE" && item.Subtype is not ("ledger-view" or "ledger-history");
    }

    /// <summary>Reads each object's definition and imports it into one model (each under its own schema).</summary>
    public async Task<DataModel?> ReadObjectsAsync(IDbSession session, IReadOnlyList<DbObject> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        var inspector = (ISchemaInspector)session;
        var model = new DataModel { Engine = SqlServerUrl.DriverId, Name = "database", Schemas = [] };
        foreach (var item in objects.Where(Importable))
        {
            var schemaName = item.Ancestor(ObjectKind.Schema)?.Name ?? DefaultSchema;
            var ddl = await inspector.GetDefinitionAsync(item, cancellationToken).ConfigureAwait(false);
            if (ddl is null)
            {
                continue;
            }

            var imported = ImportScript(ddl, schemaName);
            model.DataTypes.AddRange(imported.DataTypes);
            imported.Schemas.RemoveAll(s => item.Kind == ObjectKind.Type && s.Tables.Count + s.Views.Count + s.Routines.Count + s.Sequences.Count + s.Synonyms.Count == 0);
            foreach (var source in imported.Schemas)
            {
                var schema = model.Schemas.FirstOrDefault(s => s.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase));
                if (schema is null)
                {
                    model.Schemas.Add(schema = new ModelSchema { Name = source.Name });
                }

                schema.Tables.AddRange(source.Tables);
                schema.Views.AddRange(source.Views);
                schema.Routines.AddRange(source.Routines);
                schema.Sequences.AddRange(source.Sequences);
                schema.Synonyms.AddRange(source.Synonyms);
                foreach (var table in source.Tables.Where(_ => item.Kind == ObjectKind.Table))
                {
                    table.Comment ??= item.Comment;
                    foreach (var column in item.ChildrenOf(ObjectKind.Column).Where(c => c.Comment is not null))
                    {
                        table.Column(column.Name)?.Let(c => c.Comment ??= column.Comment);
                    }
                }
            }
        }

        return model;
    }

    /// <summary>A fragment's own text, as written in the script.</summary>
    internal static string Text(TSqlFragment fragment)
    {
        var text = new StringBuilder();
        for (var i = fragment.FirstTokenIndex; i <= fragment.LastTokenIndex; i++)
        {
            text.Append(fragment.ScriptTokenStream[i].Text);
        }

        return text.ToString();
    }

    /// <summary>The text of a statement after a fragment and the parenthesis that closes it (an index's options), or null.</summary>
    internal static string? Tail(TSqlFragment statement, TSqlFragment after)
    {
        var text = new StringBuilder();
        for (var i = after.LastTokenIndex + 1; i <= statement.LastTokenIndex; i++)
        {
            text.Append(statement.ScriptTokenStream[i].Text);
        }

        var tail = text.ToString().Trim().TrimStart(')').Trim().TrimEnd(';').Trim();
        return tail.Length > 0 ? tail : null;
    }

    /// <summary>Reads statements into a model, schema by schema.</summary>
    private sealed class Importer(DataModel model, string defaultSchema)
    {
        public DataModel Model => model;

        private readonly Dictionary<string, (string Range, List<string> Values)> _functions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _schemes = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Schema, ModelTable Table, string Scheme)> _partitioned = [];

        private ModelSchema Schema(string? name)
        {
            name = name is { Length: > 0 } ? name : defaultSchema;
            var schema = model.Schemas.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (schema is null)
            {
                model.Schemas.Add(schema = new ModelSchema { Name = name });
            }

            return schema;
        }

        private ModelSchema Schema(SchemaObjectName name) => Schema(name.SchemaIdentifier?.Value);

        private ModelTable? Table(SchemaObjectName name) => Schema(name).Table(name.BaseIdentifier.Value);

        private ModelUser User(string name, bool role)
        {
            var user = model.Users.FirstOrDefault(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (user is null)
            {
                model.Users.Add(user = new ModelUser { Name = name, IsRole = role });
            }

            return user;
        }

        public void Read(TSqlStatement statement)
        {
            switch (statement)
            {
                case CreateSchemaStatement s:
                    Schema(s.Name.Value);
                    break;
                case CreateTableStatement s:
                    CreateTable(s);
                    break;
                case CreateIndexStatement s when Table(s.OnName) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.Name.Value,
                        Kind = s.Unique ? IndexKind.Unique : IndexKind.Index,
                        Clustered = s.Clustered,
                        Columns = [.. s.Columns.Select(IndexColumn)],
                        Included = [.. s.IncludeColumns.Select(c => c.MultiPartIdentifier.Identifiers[^1].Value)],
                        Filter = s.FilterPredicate is { } filter ? Unwrap(Text(filter)) : null,
                    });
                    break;
                case CreateColumnStoreIndexStatement s when Table(s.OnName) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.Name.Value,
                        Kind = IndexKind.Columnstore,
                        Clustered = s.Clustered ?? false,
                        Columns = [.. s.Columns.Select(c => new ModelIndexColumn { Column = c.MultiPartIdentifier.Identifiers[^1].Value })],
                        Filter = s.FilterPredicate is { } where ? Unwrap(Text(where)) : null,
                    });
                    break;
                case CreateFullTextIndexStatement s when Table(s.OnName) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.KeyIndexName.Value,
                        Kind = IndexKind.FullText,
                        Columns = [.. s.FullTextIndexColumns.Select(c => new ModelIndexColumn { Column = c.Name.Value })],
                    });
                    break;
                case CreateSpatialIndexStatement s when Table(s.Object) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.Name.Value,
                        Kind = IndexKind.Spatial,
                        Columns = [new ModelIndexColumn { Column = s.SpatialColumnName.Value }],
                        Options = s.SpatialIndexOptions.Count > 0 ? "WITH (" + string.Join(", ", s.SpatialIndexOptions.Select(Text)) + ")" : null,
                    });
                    break;
                case CreateJsonIndexStatement s when Table(s.OnName) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.Name.Value,
                        Kind = IndexKind.Json,
                        Columns = [new ModelIndexColumn { Column = s.JsonColumn.Value }],
                        Options = s.ForJsonPaths.Count > 0 ? "FOR (" + string.Join(", ", s.ForJsonPaths.Select(Text)) + ")" : null,
                    });
                    break;
                case CreateVectorIndexStatement s when Table(s.OnName) is { } table:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = s.Name.Value,
                        Kind = IndexKind.Vector,
                        Columns = [new ModelIndexColumn { Column = s.VectorColumn.Value }],
                        Options = Tail(s, s.VectorColumn),
                    });
                    break;
                case AlterTableAddTableElementStatement s when Table(s.SchemaObjectName) is { } table:
                    table.Columns.AddRange(s.Definition.ColumnDefinitions.Select(c => Column(table, c, Schema(s.SchemaObjectName).Name)));
                    Constraints(table, s.Definition, s.SchemaObjectName.SchemaIdentifier?.Value);
                    break;
                case AlterTableConstraintModificationStatement { ConstraintEnforcement: ConstraintEnforcement.NoCheck } s when Table(s.SchemaObjectName) is { } table:
                    foreach (var name in s.ConstraintNames)
                    {
                        table.Checks.FirstOrDefault(c => c.Name.Equals(name.Value, StringComparison.OrdinalIgnoreCase))?.Let(c => c.Enforced = false);
                    }

                    break;
                case CreateTriggerStatement { TriggerObject.TriggerScope: TriggerScope.Normal } s when Table(s.TriggerObject.Name) is { } table:
                    table.Triggers.Add(new ModelTrigger
                    {
                        Name = s.Name.BaseIdentifier.Value,
                        Timing = s.TriggerType == TriggerType.InsteadOf ? "INSTEAD OF" : "AFTER",
                        Event = string.Join(", ", s.TriggerActions.Select(a => a.TriggerActionType.ToString().ToUpperInvariant())),
                        Body = Text(s.StatementList),
                    });
                    break;
                case ViewStatementBody s:
                    Schema(s.SchemaObjectName).Views.Add(new ModelView
                    {
                        Name = s.SchemaObjectName.BaseIdentifier.Value,
                        Definition = Text(s.SelectStatement).Trim(),
                        SchemaBinding = s.ViewOptions.Any(o => o.OptionKind == ViewOptionKind.SchemaBinding),
                        CheckOption = s.WithCheckOption ? "CASCADED" : null,
                    });
                    break;
                case ProcedureStatementBody s:
                    Schema(s.ProcedureReference.Name).Routines.Add(new ModelRoutine { Name = s.ProcedureReference.Name.BaseIdentifier.Value, Kind = "procedure", Definition = Text(s).Trim() });
                    break;
                case FunctionStatementBody s:
                    Schema(s.Name).Routines.Add(new ModelRoutine { Name = s.Name.BaseIdentifier.Value, Kind = "function", Definition = Text(s).Trim() });
                    break;
                case CreateSequenceStatement s:
                    Schema(s.Name).Sequences.Add(Sequence(s));
                    break;
                case CreateSynonymStatement s:
                    Schema(s.Name).Synonyms.Add(new ModelSynonym { Name = s.Name.BaseIdentifier.Value, Target = Text(s.ForName) });
                    break;
                case CreateTypeUddtStatement s:
                    model.DataTypes.Add(new ModelDataType { Name = TypeName(s.Name), Kind = DataTypeKind.Distinct, BaseType = TypeText(s.DataType) });
                    break;
                case CreateTypeTableStatement s:
                    model.DataTypes.Add(new ModelDataType
                    {
                        Name = TypeName(s.Name),
                        Kind = DataTypeKind.Structured,
                        Fields = [.. s.Definition.ColumnDefinitions.Select(c => new ModelTypeField { Name = c.ColumnIdentifier.Value, Type = TypeText(c.DataType) })],
                    });
                    break;
                case CreateRoleStatement s:
                    User(s.Name.Value, role: true);
                    break;
                case CreateUserStatement s:
                    User(s.Name.Value, role: false).Host = s.UserLoginOption is { UserLoginOptionType: UserLoginOptionType.Login, Identifier: { } login } ? login.Value : "%";
                    break;
                case AlterRoleStatement { Action: AddMemberAlterRoleAction add } s:
                    User(add.Member.Value, role: false).Roles.Add(s.Name.Value);
                    break;
                case GrantStatement s:
                    Grant(s);
                    break;
                case CreatePartitionFunctionStatement s:
                    _functions[s.Name.Value] = (s.Range == PartitionFunctionRange.Left ? "RANGE LEFT" : "RANGE RIGHT", [.. s.BoundaryValues.Select(Text)]);
                    break;
                case CreatePartitionSchemeStatement s:
                    _schemes[s.Name.Value] = s.PartitionFunction.Value;
                    break;
                case ExecuteStatement s:
                    Comment(s);
                    break;
            }
        }

        /// <summary>A user type's name: qualified when its schema is not dbo.</summary>
        private string TypeName(SchemaObjectName name) =>
            (name.SchemaIdentifier?.Value ?? defaultSchema) is var schema && !schema.Equals("dbo", StringComparison.OrdinalIgnoreCase)
                ? schema + "." + name.BaseIdentifier.Value
                : name.BaseIdentifier.Value;

        private static ModelIndexColumn IndexColumn(ColumnWithSortOrder column) => new()
        {
            Column = column.Column.MultiPartIdentifier.Identifiers[^1].Value,
            Descending = column.SortOrder == SortOrder.Descending,
        };

        private void CreateTable(CreateTableStatement statement)
        {
            var schema = Schema(statement.SchemaObjectName);
            var table = new ModelTable
            {
                Name = statement.SchemaObjectName.BaseIdentifier.Value,
                Graph = statement.AsNode ? "node" : statement.AsEdge ? "edge" : null,
            };
            schema.Tables.RemoveAll(t => t.Name.Equals(table.Name, StringComparison.OrdinalIgnoreCase));
            schema.Tables.Add(table);
            if (statement.Definition is { } definition)
            {
                // Ledger columns (transaction ids, sequence numbers) belong to the ledger, which the model does not keep.
                foreach (var column in definition.ColumnDefinitions.Where(c => c.GeneratedAlways is null or GeneratedAlwaysType.RowStart or GeneratedAlwaysType.RowEnd))
                {
                    table.Columns.Add(Column(table, column, schema.Name));
                }

                Constraints(table, definition, schema.Name);
                foreach (var index in definition.Indexes)
                {
                    var kind = index.IndexType?.IndexTypeKind;
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = index.Name.Value,
                        Kind = kind is IndexTypeKind.ClusteredColumnStore or IndexTypeKind.NonClusteredColumnStore ? IndexKind.Columnstore : index.Unique ? IndexKind.Unique : IndexKind.Index,
                        Clustered = kind switch
                        {
                            IndexTypeKind.Clustered or IndexTypeKind.ClusteredColumnStore => true,
                            IndexTypeKind.NonClustered or IndexTypeKind.NonClusteredHash or IndexTypeKind.NonClusteredColumnStore => false,
                            _ => null,
                        },
                        Using = kind == IndexTypeKind.NonClusteredHash ? "HASH" : null,
                        BucketCount = BucketCount(index.IndexOptions),
                        Columns = [.. index.Columns.Select(IndexColumn)],
                        Included = [.. index.IncludeColumns.Select(c => c.MultiPartIdentifier.Identifiers[^1].Value)],
                        Filter = index.FilterPredicate is { } filter ? Unwrap(Text(filter)) : null,
                    });
                }

                if (definition.SystemTimePeriod is { } period)
                {
                    table.Column(period.StartTimeColumn.Value)?.Let(c => c.GeneratedAlways ??= "ROW START");
                    table.Column(period.EndTimeColumn.Value)?.Let(c => c.GeneratedAlways ??= "ROW END");
                }
            }

            foreach (var option in statement.Options)
            {
                switch (option)
                {
                    case MemoryOptimizedTableOption memory:
                        table.MemoryOptimized = memory.OptionState == OptionState.On;
                        break;
                    case DurabilityTableOption durability:
                        table.Durability = durability.DurabilityTableOptionKind == DurabilityTableOptionKind.SchemaOnly ? "SCHEMA_ONLY" : "SCHEMA_AND_DATA";
                        break;
                    case SystemVersioningTableOption versioning:
                        table.SystemVersioned = versioning.OptionState == OptionState.On;
                        table.HistoryTable = versioning.HistoryTable is { } history ? Text(history).Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal) : null;
                        if (table.HistoryTable is { } named && (named.Equals($"{schema.Name}.{table.Name}_history", StringComparison.OrdinalIgnoreCase) || named.Equals(table.Name + "_history", StringComparison.OrdinalIgnoreCase)))
                        {
                            table.HistoryTable = null; // the name forward engineering gives
                        }

                        break;
                    case TableDataCompressionOption compression:
                        table.Compression = compression.DataCompressionOption.CompressionLevel.ToString().ToUpperInvariant();
                        break;
                }
            }

            if (statement.OnFileGroupOrPartitionScheme is { } on)
            {
                var name = on.Name.Identifier?.Value ?? (on.Name.ValueExpression is { } value ? Text(value).Trim('\'') : string.Empty);
                if (on.PartitionSchemeColumns.Count > 0)
                {
                    table.Partitioning = new ModelPartitioning { Method = "SCHEME", Scheme = name, Expression = on.PartitionSchemeColumns[0].Value };
                    _partitioned.Add((schema.Name, table, name));
                }
                else if (!name.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase))
                {
                    table.Filegroup = name;
                }
            }
        }

        private static int? BucketCount(IList<IndexOption> options) =>
            options.OfType<IndexExpressionOption>().FirstOrDefault(o => o.OptionKind == IndexOptionKind.BucketCount) is { Expression: { } count }
                && int.TryParse(Text(count), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

        private static ModelColumn Column(ModelTable table, ColumnDefinition column, string schema)
        {
            var model = new ModelColumn
            {
                Name = column.ColumnIdentifier.Value,
                Type = column.DataType is null ? string.Empty : TypeText(column.DataType),
                AutoIncrement = column.IdentityOptions is not null,
                IdentitySeed = column.IdentityOptions?.IdentitySeed is { } seed && Text(seed) is var s && s != "1" ? s : null,
                IdentityIncrement = column.IdentityOptions?.IdentityIncrement is { } step && Text(step) is var i && i != "1" ? i : null,
                Default = column.DefaultConstraint is { } d ? Unwrap(Text(d.Expression)) : null,
                Collation = column.Collation?.Value,
                Generated = column.ComputedColumnExpression is { } computed ? Unwrap(Text(computed)) : null,
                Stored = column.IsPersisted,
                Sparse = column.StorageOptions?.SparseOption == SparseColumnOption.Sparse,
                GeneratedAlways = column.GeneratedAlways switch
                {
                    GeneratedAlwaysType.RowStart => "ROW START",
                    GeneratedAlwaysType.RowEnd => "ROW END",
                    _ => null,
                },
                Hidden = column.IsHidden,
            };
            foreach (var constraint in column.Constraints)
            {
                switch (constraint)
                {
                    case NullableConstraintDefinition nullable:
                        model.NotNull = !nullable.Nullable;
                        break;
                    case UniqueConstraintDefinition unique:
                        table.Indexes.Add(Key(unique, [new ModelIndexColumn { Column = model.Name }]));
                        model.NotNull |= unique.IsPrimaryKey;
                        break;
                    case CheckConstraintDefinition check:
                        table.Checks.Add(new ModelCheck { Name = check.ConstraintIdentifier?.Value ?? string.Empty, Expression = Unwrap(Text(check.CheckCondition)) });
                        break;
                    case ForeignKeyConstraintDefinition foreign:
                        table.ForeignKeys.Add(Foreign(foreign, [model.Name], schema));
                        break;
                }
            }

            if (column.Index is { } index)
            {
                table.Indexes.Add(new ModelIndex
                {
                    Name = index.Name.Value,
                    Kind = index.Unique ? IndexKind.Unique : IndexKind.Index,
                    Using = index.IndexType?.IndexTypeKind == IndexTypeKind.NonClusteredHash ? "HASH" : null,
                    BucketCount = BucketCount(index.IndexOptions),
                    Columns = [new ModelIndexColumn { Column = model.Name }],
                });
            }

            model.NotNull |= model.AutoIncrement && column.Constraints.OfType<NullableConstraintDefinition>().All(n => !n.Nullable);
            return model;
        }

        /// <summary>A type as written, upper-cased up to its parameters ("nvarchar(50)" → "NVARCHAR(50)").</summary>
        private static string TypeText(DataTypeReference type)
        {
            var text = Text(type);
            var open = text.IndexOf('(', StringComparison.Ordinal);
            var name = (open < 0 ? text : text[..open]).Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal);
            var builtIn = type is SqlDataTypeReference || SqlServerDialect.Types.Split(' ').Contains(name, StringComparer.OrdinalIgnoreCase);
            var parameters = open < 0 ? string.Empty : text[open..].Replace(" ", string.Empty, StringComparison.Ordinal).Replace(",", ", ", StringComparison.Ordinal).ToUpperInvariant();
            return (builtIn ? name.ToUpperInvariant() : name) + parameters;
        }

        /// <summary>The expression inside the parentheses the server puts around defaults and checks: "((0))" → "0".</summary>
        internal static string Unwrap(string text)
        {
            text = text.Trim();
            while (text.Length > 1 && text[0] == '(' && text[^1] == ')' && Balanced(text[1..^1]))
            {
                text = text[1..^1].Trim();
            }

            return text;
        }

        private static ModelIndex Key(UniqueConstraintDefinition unique, List<ModelIndexColumn> columns) => new()
        {
            Name = unique.ConstraintIdentifier?.Value ?? string.Empty,
            Kind = unique.IsPrimaryKey ? IndexKind.Primary : IndexKind.Unique,
            Clustered = unique.IndexType?.IndexTypeKind == IndexTypeKind.NonClusteredHash ? false : unique.Clustered,
            Using = unique.IndexType?.IndexTypeKind == IndexTypeKind.NonClusteredHash ? "HASH" : null,
            BucketCount = BucketCount(unique.IndexOptions),
            Columns = columns,
        };

        private void Constraints(ModelTable table, TableDefinition definition, string? schema)
        {
            foreach (var constraint in definition.TableConstraints)
            {
                switch (constraint)
                {
                    case UniqueConstraintDefinition unique:
                        table.Indexes.Add(Key(unique, [.. unique.Columns.Select(IndexColumn)]));
                        foreach (var column in unique.IsPrimaryKey ? unique.Columns : [])
                        {
                            table.Column(column.Column.MultiPartIdentifier.Identifiers[^1].Value)?.Let(c => c.NotNull = true);
                        }

                        break;
                    case CheckConstraintDefinition check:
                        table.Checks.Add(new ModelCheck { Name = check.ConstraintIdentifier?.Value ?? string.Empty, Expression = Unwrap(Text(check.CheckCondition)) });
                        break;
                    case ForeignKeyConstraintDefinition foreign:
                        table.ForeignKeys.Add(Foreign(foreign, [.. foreign.Columns.Select(c => c.Value)], schema ?? defaultSchema));
                        break;
                    case DefaultConstraintDefinition { Column: { } column } value:
                        table.Column(column.Value)?.Let(c => c.Default = Unwrap(Text(value.Expression)));
                        break;
                }
            }

        }

        private static ModelForeignKey Foreign(ForeignKeyConstraintDefinition foreign, List<string> columns, string schema) => new()
        {
            Name = foreign.ConstraintIdentifier?.Value ?? string.Empty,
            Columns = columns,
            ReferencedSchema = foreign.ReferenceTableName.SchemaIdentifier?.Value is { } s && !s.Equals(schema, StringComparison.OrdinalIgnoreCase) ? s : null,
            ReferencedTable = foreign.ReferenceTableName.BaseIdentifier.Value,
            ReferencedColumns = [.. foreign.ReferencedTableColumns.Select(c => c.Value)],
            OnDelete = Action(foreign.DeleteAction),
            OnUpdate = Action(foreign.UpdateAction),
        };

        private static string? Action(DeleteUpdateAction action) => action switch
        {
            DeleteUpdateAction.Cascade => "CASCADE",
            DeleteUpdateAction.SetNull => "SET NULL",
            DeleteUpdateAction.SetDefault => "SET DEFAULT",
            _ => null,
        };

        private static ModelSequence Sequence(CreateSequenceStatement statement)
        {
            var sequence = new ModelSequence { Name = statement.Name.BaseIdentifier.Value };
            foreach (var option in statement.SequenceOptions)
            {
                var value = option is ScalarExpressionSequenceOption { OptionValue: { } expression } ? Text(expression) : null;
                switch (option.OptionKind)
                {
                    case SequenceOptionKind.As:
                        sequence.Type = TypeText(((DataTypeSequenceOption)option).DataType);
                        break;
                    case SequenceOptionKind.Start:
                        sequence.Start = value;
                        break;
                    case SequenceOptionKind.Increment:
                        sequence.Increment = value;
                        break;
                    case SequenceOptionKind.MinValue:
                        sequence.Minimum = option.NoValue ? null : value;
                        break;
                    case SequenceOptionKind.MaxValue:
                        sequence.Maximum = option.NoValue ? null : value;
                        break;
                    case SequenceOptionKind.Cycle:
                        sequence.Cycle = !option.NoValue;
                        break;
                    case SequenceOptionKind.Cache:
                        sequence.Cache = option.NoValue ? "0" : value;
                        break;
                }
            }

            sequence.Increment = sequence.Increment == "1" ? null : sequence.Increment;
            return sequence;
        }

        private void Grant(GrantStatement statement)
        {
            var target = statement.SecurityTargetObject;
            var parts = target?.ObjectName?.MultiPartIdentifier.Identifiers.Select(i => i.Value).ToList() ?? [];
            var (schema, name) = target?.ObjectKind == SecurityObjectKind.Schema ? (parts[^1], "*")
                : parts.Count == 0 ? ("*", "*")
                : (parts.Count > 1 ? parts[^2] : defaultSchema, parts[^1]);
            foreach (var principal in statement.Principals.Where(p => p.Identifier is not null))
            {
                User(principal.Identifier.Value, role: false).Privileges.Add(new ModelPrivilege
                {
                    Schema = schema,
                    Object = name,
                    Privileges = [.. statement.Permissions.Select(p => string.Join(" ", p.Identifiers.Select(i => i.Value.ToUpperInvariant())))],
                    GrantOption = statement.WithGrantOption,
                });
            }
        }

        /// <summary>An EXEC sp_addextendedproperty of an MS_Description: the comment of a schema, table, column, view, routine or sequence.</summary>
        private void Comment(ExecuteStatement statement)
        {
            if (statement.ExecuteSpecification.ExecutableEntity is not ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } procedure } call
                || !procedure.BaseIdentifier.Value.Equals("sp_addextendedproperty", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var values = call.Parameters.Select((p, i) => (Name: p.Variable?.Name.TrimStart('@').ToLowerInvariant() ?? Positional(i), Value: p.ParameterValue is StringLiteral s ? s.Value : null))
                .ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
            if (values.GetValueOrDefault("name") != "MS_Description" || values.GetValueOrDefault("value") is not { } comment || values.GetValueOrDefault("level0name") is not { } schemaName)
            {
                return;
            }

            var schema = Schema(schemaName);
            var objectName = values.GetValueOrDefault("level1name");
            var column = values.GetValueOrDefault("level2name");
            switch (values.GetValueOrDefault("level1type")?.ToUpperInvariant())
            {
                case null:
                    schema.Comment = comment;
                    break;
                case "TABLE" when schema.Table(objectName!) is { } table:
                    if (column is null)
                    {
                        table.Comment = comment;
                    }
                    else
                    {
                        table.Column(column)?.Let(c => c.Comment = comment);
                    }

                    break;
                case "VIEW":
                    schema.Views.FirstOrDefault(v => v.Name.Equals(objectName, StringComparison.OrdinalIgnoreCase))?.Let(v => v.Comment = comment);
                    break;
                case "PROCEDURE" or "FUNCTION":
                    schema.Routines.FirstOrDefault(r => r.Name.Equals(objectName, StringComparison.OrdinalIgnoreCase))?.Let(r => r.Comment = comment);
                    break;
                case "SEQUENCE":
                    schema.Sequences.FirstOrDefault(q => q.Name.Equals(objectName, StringComparison.OrdinalIgnoreCase))?.Let(q => q.Comment = comment);
                    break;
            }
        }

        private static readonly string[] Positions = ["name", "value", "level0type", "level0name", "level1type", "level1name", "level2type", "level2name"];

        private static string Positional(int index) => index < Positions.Length ? Positions[index] : "extra" + index;

        /// <summary>Tables on a scheme the script creates (ps_table on pf_table): their RANGE and boundaries.</summary>
        public void Finish()
        {
            foreach (var (_, table, scheme) in _partitioned)
            {
                if (scheme.Equals("ps_" + table.Name, StringComparison.OrdinalIgnoreCase) && _schemes.TryGetValue(scheme, out var function)
                    && function.Equals("pf_" + table.Name, StringComparison.OrdinalIgnoreCase) && _functions.TryGetValue(function, out var range))
                {
                    table.Partitioning!.Method = range.Range;
                    table.Partitioning.Scheme = null;
                    table.Partitioning.Partitions = [.. range.Values.Select((v, i) => new ModelPartition { Name = "p" + (i + 1), Values = v })];
                }
            }
        }
    }
}

/// <summary>Runs an action on a value inside an expression.</summary>
internal static class LetExtension
{
    public static void Let<T>(this T value, Action<T> action) => action(value);
}
