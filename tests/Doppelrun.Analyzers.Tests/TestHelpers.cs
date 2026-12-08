using Microsoft.CodeAnalysis.Testing;

namespace Doppelrun.Analyzers.Tests;

internal static class TestHelpers
{
    public const string AspNetStubs = """
        namespace Microsoft.AspNetCore.Routing
        {
            public interface IEndpointRouteBuilder
            {
            }
        }

        namespace Microsoft.AspNetCore.Http
        {
            public class HttpContext
            {
            }
        }

        namespace Microsoft.AspNetCore.Mvc
        {
            public abstract class ControllerBase
            {
            }
        }

        namespace Microsoft.AspNetCore.Builder
        {
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Routing;

            public static class EndpointRouteBuilderExtensions
            {
                public static void MapGet(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
                public static void MapPost(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
                public static void MapPut(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
                public static void MapDelete(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
                public static void MapPatch(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
                public static void MapMethods(this IEndpointRouteBuilder endpoints, string pattern, IEnumerable<string> httpMethods, Delegate handler) { }
                public static void Map(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) { }
            }
        }
        """;

    public static ReferenceAssemblies Net80 => ReferenceAssemblies.Net.Net80;
}
