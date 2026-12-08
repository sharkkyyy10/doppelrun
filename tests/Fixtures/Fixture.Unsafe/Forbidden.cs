using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;

namespace Fixture.Unsafe;

/// <summary>References to I/O and non-determinism, for the IL safety scan tests.</summary>
public static class Forbidden
{
    public static HttpClient Http() => new();

    public static Socket Socket() => new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

    public static void Write() => File.WriteAllText("x", "y");

    public static FileStream Stream() => new("x", FileMode.Create);

    public static Process? Run() => Process.Start("true");

    public static void Quit() => Environment.Exit(1);

    public static void Open(DbConnection connection) => connection.Open();

    public static Random Random() => new();

    public static DateTime Now() => DateTime.UtcNow;

    public static Guid Id() => Guid.NewGuid();
}
