using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-03, SC-04, SC-12 - piano 051, par. 5.1 e piano 054, par. 5.1, criteri 1 e 2: ambiente dei processi avviati
// come cliente ad elenco di variabili ammesse (I-A).
public sealed class ChildEnvironmentTests
{
    private static readonly HashSet<string> UserVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "USERNAME", "USERDOMAIN", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA",
        "TEMP", "TMP", "PUBLIC", "SESSIONNAME", "LOGONSERVER", "OneDrive",
    };

    private static readonly Dictionary<string, string?> Machine = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["windir"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramW6432"] = null,
        ["ComSpec"] = @"C:\Windows\system32\cmd.exe",
        ["Path"] = @"C:\Windows\system32;C:\Windows",
    };

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-04")]
    [InlineData("NODE_OPTIONS")]
    [InlineData("node_options")]
    [InlineData("ELECTRON_RUN_AS_NODE")]
    [InlineData("QT_PLUGIN_PATH")]
    [InlineData("QT_QPA_PLATFORM_PLUGIN_PATH")]
    [InlineData("JAVA_TOOL_OPTIONS")]
    [InlineData("_JAVA_OPTIONS")]
    [InlineData("__COMPAT_LAYER")]
    [InlineData("_NT_SYMBOL_PATH")]
    [InlineData("CORE_LIMIT")]
    [InlineData("FOO")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("COR_ENABLE_PROFILING")]
    [InlineData("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")]
    public void Sanitize_UserVariableNotAllowed_Removed(string name)
    {
        var result = ChildEnvironment.Sanitize([new(name, "--require x"), new("USERNAME", "Cliente")], Machine, UserVariables);

        Assert.DoesNotContain(result, v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result, v => v.Key == "USERNAME" && v.Value == "Cliente");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-04")]
    public void Sanitize_OnlyAllowedAndDriveDirectoriesFromUserBlock()
    {
        KeyValuePair<string, string>[] user =
        [
            new("NODE_OPTIONS", "--require x"),
            new("node_options", "--require y"),
            new("ELECTRON_RUN_AS_NODE", "1"),
            new("QT_PLUGIN_PATH", @"C:\Users\c\qt"),
            new("QT_QPA_PLATFORM_PLUGIN_PATH", @"C:\Users\c\qt"),
            new("JAVA_TOOL_OPTIONS", "-javaagent:x.jar"),
            new("_JAVA_OPTIONS", "-javaagent:x.jar"),
            new("__COMPAT_LAYER", "RunAsInvoker"),
            new("_NT_SYMBOL_PATH", @"C:\Users\c\sym"),
            new("CORE_LIMIT", "1"),
            new("FOO", "bar"),
            new("USERPROFILE", @"C:\Users\c"),
            new("TEMP", @"C:\Users\c\AppData\Local\Temp"),
            new("=C:", @"C:\"),
        ];

        var result = ChildEnvironment.Sanitize(user, new Dictionary<string, string?>(), UserVariables, out var discarded);

        Assert.Equal([new("=C:", @"C:\"), new("TEMP", @"C:\Users\c\AppData\Local\Temp"), new("USERPROFILE", @"C:\Users\c")], result);
        Assert.Equal(11, discarded);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_MachineValuesWin_AllowedOnlyFromUser_PrefixesRemovedFromMachine_SortedWithoutDuplicates()
    {
        var machine = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Path"] = @"C:\Windows",
            ["PATHEXT"] = ".COM;.EXE",
            ["PROCESSOR_ARCHITECTURE"] = "AMD64",
            ["COMPUTERNAME"] = "PC01",
            ["JAVA_HOME"] = @"C:\Java",
            ["USERPROFILE"] = @"C:\Windows\system32\config\systemprofile",
            ["DOTNET_ROOT"] = @"C:\dn",
            ["=ExitCode"] = "00000000",
        };
        KeyValuePair<string, string>[] user =
        [
            new("Path", @"C:\Users\c\bin"),
            new("PATHEXT", ".EXE;.EVIL"),
            new("USERPROFILE", @"C:\Users\c"),
            new("temp", @"C:\Users\c\Temp1"),
            new("TEMP", @"C:\Users\c\Temp2"),
        ];

        var result = ChildEnvironment.Sanitize(user, machine, UserVariables);
        var map = result.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(@"C:\Windows", map["Path"]);
        Assert.Equal(".COM;.EXE", map["PATHEXT"]);
        Assert.Equal("AMD64", map["PROCESSOR_ARCHITECTURE"]);
        Assert.Equal("PC01", map["COMPUTERNAME"]);
        Assert.Equal(@"C:\Java", map["JAVA_HOME"]);
        Assert.Equal(@"C:\Users\c", map["USERPROFILE"]);
        Assert.False(map.ContainsKey("DOTNET_ROOT"));
        Assert.False(map.ContainsKey("=ExitCode"));

        // Duplicati senza distinzione di maiuscole: l'ultima vince.
        Assert.Equal(@"C:\Users\c\Temp2", map["TEMP"]);
        Assert.Equal(result.Count, map.Count);
        Assert.Equal(result.Select(v => v.Key).Order(StringComparer.OrdinalIgnoreCase), result.Select(v => v.Key));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_AllowedVariableMissingInUserBlock_NeverTakesMachineValue()
    {
        var machine = new Dictionary<string, string?> { ["TEMP"] = @"C:\Windows\TEMP", ["SystemRoot"] = @"C:\Windows" };

        var result = ChildEnvironment.Sanitize([new("USERNAME", "Cliente")], machine, UserVariables);

        Assert.DoesNotContain(result, v => v.Key == "TEMP");
        Assert.Contains(result, v => v.Key == "SystemRoot" && v.Value == @"C:\Windows");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_MachineVariableWithoutValue_Removed()
    {
        var result = ChildEnvironment.Sanitize([new("ProgramW6432", @"C:\Users\Cliente\c")], Machine, UserVariables);

        Assert.DoesNotContain(result, v => v.Key == "ProgramW6432");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_ForbiddenNameInAllowedSet_StillRemoved()
    {
        // Il validatore lo impedisce; il filtro non si fida comunque della configurazione.
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NODE_OPTIONS", "DOTNET_X", "USERNAME" };

        var result = ChildEnvironment.Sanitize([new("NODE_OPTIONS", "x"), new("DOTNET_X", "y"), new("USERNAME", "c")], new Dictionary<string, string?>(), allowed);

        Assert.Equal([new("USERNAME", "c")], result);
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("TEMP", null)]
    [InlineData("OneDrive", null)]
    [InlineData("", "malformed")]
    [InlineData("A=B", "malformed")]
    [InlineData(" TEMP", "malformed")]
    [InlineData("TEMP ", "malformed")]
    [InlineData("A\0B", "malformed")]
    [InlineData("DOTNET_X", "forbidden-prefix")]
    [InlineData("webview2_x", "forbidden-prefix")]
    [InlineData("NODE_OPTIONS", "forbidden-name")]
    [InlineData("path", "forbidden-name")]
    [InlineData("LD_PRELOAD", "forbidden-name")]
    public void CheckUserVariableName(string name, string? expected) =>
        Assert.Equal(expected, ChildEnvironment.CheckUserVariableName(name));

    [Fact]
    [Trait("Req", "NF-09")]
    public void CheckUserVariableName_TooLong_Malformed() =>
        Assert.Equal("malformed", ChildEnvironment.CheckUserVariableName(new string('A', 256)));

    [Fact]
    [Trait("Req", "AG-12")]
    public void ToNativeBlock_DoubleNullTerminated()
    {
        var block = ChildEnvironment.ToNativeBlock([new("A", "1"), new("=C:", @"C:\")]);

        Assert.Equal("A=1\0=C:=C:\\\0\0", new string(block));
        Assert.Equal("\0\0", new string(ChildEnvironment.ToNativeBlock([])));
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void ToNativeBlock_NullCharacterInValue_Throws() =>
        Assert.Throws<ArgumentException>(() => ChildEnvironment.ToNativeBlock([new("A", "1\0B=2")]));
}
