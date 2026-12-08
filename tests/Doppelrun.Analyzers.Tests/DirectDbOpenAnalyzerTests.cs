using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

public sealed class DirectDbOpenAnalyzerTests
{
    [Fact]
    public async Task DbConnectionOpenAndOpenAsync_ReportDR002()
    {
        const string source = """
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;

            public class Repository
            {
                public void OpenSync(DbConnection connection)
                {
                    {|DR002:connection.Open()|};
                }

                public async Task OpenAsyncNoArgs(DbConnection connection)
                {
                    await {|DR002:connection.OpenAsync()|};
                }

                public async Task OpenAsyncWithToken(DbConnection connection, CancellationToken ct)
                {
                    await {|DR002:connection.OpenAsync(ct)|};
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectDbOpenAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task DerivedConnectionOverrides_ReportDR002()
    {
        const string source = """
            using System.Data;
            using System.Data.Common;
            using System.Threading;
            using System.Threading.Tasks;

            public class SqliteConnection : DbConnection
            {
                public override string ConnectionString { get; set; } = "";
                public override string Database => "";
                public override string DataSource => "";
                public override string ServerVersion => "";
                public override ConnectionState State => ConnectionState.Closed;
                public override void ChangeDatabase(string databaseName) { }
                public override void Close() { }
                public override void Open() { }
                public override Task OpenAsync(CancellationToken cancellationToken) => Task.CompletedTask;
                protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new System.NotImplementedException();
                protected override DbCommand CreateDbCommand() => throw new System.NotImplementedException();
            }

            public sealed class CustomSqliteConnection : SqliteConnection
            {
                public override void Open() { }
            }

            public class Repository
            {
                public async Task UseDerived(SqliteConnection sqlite, CustomSqliteConnection custom, CancellationToken ct)
                {
                    {|DR002:sqlite.Open()|};
                    await {|DR002:sqlite.OpenAsync(ct)|};
                    {|DR002:custom.Open()|};
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectDbOpenAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task NonDbConnectionOpen_AndDbConnectionClose_DoNotReport()
    {
        const string source = """
            using System.Data.Common;
            using System.Threading.Tasks;

            public class Gate
            {
                public void Open() { }
                public Task OpenAsync() => Task.CompletedTask;
            }

            public class Repository
            {
                public async Task Run(Gate gate, DbConnection connection)
                {
                    gate.Open();
                    await gate.OpenAsync();
                    connection.Close();
                }
            }
            """;

        var test = new CSharpAnalyzerTest<DirectDbOpenAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
        };

        await test.RunAsync();
    }
}
