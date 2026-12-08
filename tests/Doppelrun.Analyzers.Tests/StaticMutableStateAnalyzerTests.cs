using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

public sealed class StaticMutableStateAnalyzerTests
{
    [Fact]
    public async Task StaticMutableFieldInConsoleApp_ReportsDR004()
    {
        const string source = """
            public class AppState
            {
                private static int {|DR004:_counter|};
                public static string {|DR004:LastUser|} = "";
            }

            public static class Program
            {
                public static void Main() { }
            }
            """;

        var test = new CSharpAnalyzerTest<StaticMutableStateAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
            TestState =
            {
                OutputKind = OutputKind.ConsoleApplication,
            },
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task StaticMutableFieldInWindowsApp_ReportsDR004()
    {
        const string source = """
            public class AppState
            {
                private static int {|DR004:_counter|};
            }

            public static class Program
            {
                public static void Main() { }
            }
            """;

        var test = new CSharpAnalyzerTest<StaticMutableStateAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
            TestState =
            {
                OutputKind = OutputKind.WindowsApplication,
            },
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task StaticReadOnly_Const_AndInstanceFields_InConsoleApp_DoNotReport()
    {
        const string source = """
            using System.Collections.Generic;

            public class AppState
            {
                private const int MaxItems = 10;
                private static readonly List<string> Items = new();
                private int _instanceCounter;
                public static int AutoProp { get; set; }
            }

            public static class Program
            {
                public static void Main() { }
            }
            """;

        var test = new CSharpAnalyzerTest<StaticMutableStateAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
            TestState =
            {
                OutputKind = OutputKind.ConsoleApplication,
            },
        };

        await test.RunAsync();
    }

    [Fact]
    public async Task StaticMutableFieldInClassLibrary_DoesNotReport()
    {
        const string source = """
            public class LibraryState
            {
                private static int _counter;
                public static string LastUser = "";
            }
            """;

        var test = new CSharpAnalyzerTest<StaticMutableStateAnalyzer, DefaultVerifier>
        {
            ReferenceAssemblies = TestHelpers.Net80,
            TestCode = source,
            TestState =
            {
                OutputKind = OutputKind.DynamicallyLinkedLibrary,
            },
        };

        await test.RunAsync();
    }
}
