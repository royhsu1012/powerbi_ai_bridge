using Xunit;

namespace PBIBridgeCSharp.Tests;

public class DependencyTests {
    /// <summary>核心只能依賴 .NET 本身，之後才能換上不同的連接器與主機。</summary>
    [Fact]
    public void CoreReferencesOnlyTheRuntime() {
        var others = typeof(DataGuard).Assembly.GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => !n.StartsWith("System.") || n.StartsWith("System.Windows") || n.StartsWith("System.Management"));
        Assert.Empty(others);
    }
}
