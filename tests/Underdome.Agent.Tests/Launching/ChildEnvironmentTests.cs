using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Launching;

// Req: SC-01, SC-03, SC-04, SC-07, SC-12 - piano 051, par. 5.1; piano 054, par. 5.1, criteri 1 e 2; piano 070, par. 5.2,
// criteri 1, 2 e 3: ambiente dei processi avviati come cliente ad elenco di variabili ammesse (I-A), variabili ricavate dal
// profilo (N-2), voci "=" scartate (N-6).
public sealed class ChildEnvironmentTests
{
    private const string Profile = @"C:\Users\cliente";

    private static readonly HashSet<string> UserVariables = new(StringComparer.OrdinalIgnoreCase) { "SESSIONNAME", "STEAM_COMPAT" };

    private static readonly IReadOnlyDictionary<string, string> Derived =
        ChildEnvironment.DeriveProfileVariables(Profile, @"C:\Users\Public", "cliente", "PC04");

    private static readonly Dictionary<string, string?> Machine = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SystemRoot"] = @"C:\Windows",
        ["windir"] = @"C:\Windows",
        ["ProgramFiles"] = @"C:\Program Files",
        ["ProgramW6432"] = null,
        ["ComSpec"] = @"C:\Windows\system32\cmd.exe",
        ["Path"] = @"C:\Windows\system32;C:\Windows",
    };

    private static IReadOnlyList<KeyValuePair<string, string>> Sanitize(
        IReadOnlyList<KeyValuePair<string, string>> user,
        IReadOnlyDictionary<string, string?>? machine = null,
        IReadOnlySet<string>? allowed = null) =>
        ChildEnvironment.Sanitize(user, machine ?? Machine, allowed ?? UserVariables, Derived, out _, out _);

    private static Dictionary<string, string> Map(IReadOnlyList<KeyValuePair<string, string>> result) =>
        result.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);

    public static TheoryData<string, string> ExpectedDerived => new()
    {
        { "USERPROFILE", @"C:\Users\cliente" },
        { "APPDATA", @"C:\Users\cliente\AppData\Roaming" },
        { "LOCALAPPDATA", @"C:\Users\cliente\AppData\Local" },
        { "TEMP", @"C:\Users\cliente\AppData\Local\Temp" },
        { "TMP", @"C:\Users\cliente\AppData\Local\Temp" },
        { "HOMEDRIVE", "C:" },
        { "HOMEPATH", @"\Users\cliente" },
        { "PUBLIC", @"C:\Users\Public" },
        { "USERNAME", "cliente" },
        { "USERDOMAIN", "PC04" },
        { "LOGONSERVER", @"\\PC04" },
    };

    // Piano 070, criterio 1: valori della tabella, qualunque cosa contenga il blocco dell'utente (anche UNC o altre cartelle).
    [Theory]
    [Trait("Req", "SC-07")]
    [Trait("Req", "SC-03")]
    [Trait("Req", "SC-12")]
    [MemberData(nameof(ExpectedDerived))]
    public void Sanitize_ProfileDerived_AlwaysFromProfile(string name, string expected)
    {
        KeyValuePair<string, string>[] user =
        [
            new("APPDATA", @"\\srv\x"),
            new("TEMP", @"D:\Games\t"),
            new("TMP", @"D:\Games\t"),
            new("USERPROFILE", @"C:\Users\altro"),
            new("HOMEPATH", @"\x"),
            new("HOMEDRIVE", "D:"),
            new("LOCALAPPDATA", @"\\?\C:\x"),
            new("PUBLIC", @"\\srv\pub"),
            new("USERNAME", "Administrator"),
            new("USERDOMAIN", "EVIL"),
            new("LOGONSERVER", @"\\srv"),
        ];
        var machine = new Dictionary<string, string?>(Machine, StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = @"C:\Windows\system32\config\systemprofile",
            ["TEMP"] = @"C:\Windows\TEMP",
            ["USERNAME"] = "PC04$",
        };

        // Anche con le variabili ricavate nell'elenco ammesso (accettate e ignorate).
        var allowed = new HashSet<string>(ChildEnvironment.ProfileDerivedVariables, StringComparer.OrdinalIgnoreCase) { "SESSIONNAME" };

        var map = Map(Sanitize(user, machine, allowed));

        Assert.Equal(expected, map[name]);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Sanitize_DerivedWithoutUserBlock_Present_PublicAbsentWhenNull()
    {
        var derived = ChildEnvironment.DeriveProfileVariables(Profile + @"\", null, "cliente", "PC04");

        var map = Map(ChildEnvironment.Sanitize([], Machine, UserVariables, derived, out var discarded, out var unsafeValues));

        Assert.Equal(Profile, map["USERPROFILE"]);
        Assert.Equal(@"\Users\cliente", map["HOMEPATH"]);
        Assert.False(map.ContainsKey("PUBLIC"));
        Assert.Equal(0, discarded);
        Assert.Equal(0, unsafeValues);
    }

    [Theory]
    [Trait("Req", "SC-07")]
    [InlineData("")]
    [InlineData(@"C:\")]
    [InlineData(@"\\srv\p")]
    [InlineData(@"Users\cliente")]
    public void DeriveProfileVariables_InvalidProfile_Throws(string profile) =>
        Assert.ThrowsAny<ArgumentException>(() => ChildEnvironment.DeriveProfileVariables(profile, null, "cliente", "PC04"));

    // Piano 070, criterio 2: altre variabili ammesse solo con valore sicuro.
    [Theory]
    [Trait("Req", "SC-12")]
    [Trait("Req", "SC-01")]
    [InlineData("Console", true)]
    [InlineData("", true)]
    [InlineData(@"\\srv\a", false)]
    [InlineData(@"\\?\C:\x", false)]
    [InlineData(@"\\.\pipe\x", false)]
    [InlineData(@"C:\a\\b", false)]
    [InlineData("a\u0007b", false)]
    [InlineData("a\nb", false)]
    [InlineData("a\u007Fb", false)]
    public void Sanitize_OtherAllowedVariable_OnlySafeValue(string value, bool kept)
    {
        var result = ChildEnvironment.Sanitize([new("SESSIONNAME", value)], Machine, UserVariables, Derived, out var discarded, out var unsafeValues);

        Assert.Equal(kept, result.Any(v => v.Key == "SESSIONNAME" && v.Value == value));
        Assert.Equal(kept ? 0 : 1, discarded);
        Assert.Equal(kept ? 0 : 1, unsafeValues);
    }

    [Fact]
    [Trait("Req", "SC-12")]
    public void Sanitize_ValueLength_2048Kept_2049Discarded()
    {
        var ok = new string('a', ChildEnvironment.MaxUserValueLength);
        var tooLong = new string('a', ChildEnvironment.MaxUserValueLength + 1);

        Assert.Contains(Sanitize([new("SESSIONNAME", ok)]), v => v.Key == "SESSIONNAME");
        Assert.DoesNotContain(Sanitize([new("SESSIONNAME", tooLong)]), v => v.Key == "SESSIONNAME");
    }

    // Piano 070, criterio 3 (N-6): nessuna voce "=" arriva ai processi del cliente.
    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_EqualsEntries_AlwaysDiscarded()
    {
        var machine = new Dictionary<string, string?>(Machine, StringComparer.OrdinalIgnoreCase) { ["=ExitCode"] = "00000000", ["=D:"] = @"D:\" };
        var allowed = new HashSet<string>(UserVariables, StringComparer.OrdinalIgnoreCase) { "=C:" };

        var result = ChildEnvironment.Sanitize(
            [new("=C:", @"C:\"), new("=ExitCode", "0"), new("=::", @"::\")], machine, allowed, Derived, out var discarded, out _);

        Assert.DoesNotContain(result, v => v.Key.StartsWith('='));
        Assert.Equal(3, discarded);
    }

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
    [InlineData("OneDrive")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("COR_ENABLE_PROFILING")]
    [InlineData("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")]
    public void Sanitize_UserVariableNotAllowed_Removed(string name)
    {
        var result = Sanitize([new(name, "--require x"), new("SESSIONNAME", "Console")]);

        Assert.DoesNotContain(result, v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result, v => v.Key == "SESSIONNAME" && v.Value == "Console");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "SC-04")]
    public void Sanitize_OnlyAllowedFromUserBlock_CountsDiscarded()
    {
        KeyValuePair<string, string>[] user =
        [
            new("NODE_OPTIONS", "--require x"),
            new("ELECTRON_RUN_AS_NODE", "1"),
            new("__COMPAT_LAYER", "RunAsInvoker"),
            new("FOO", "bar"),
            new("USERPROFILE", @"C:\Users\c"),
            new("=C:", @"C:\"),
            new("SESSIONNAME", @"\\srv\s"),
            new("STEAM_COMPAT", "1"),
        ];

        var result = ChildEnvironment.Sanitize(user, new Dictionary<string, string?>(), UserVariables, Derived, out var discarded, out var unsafeValues);
        var map = Map(result);

        Assert.Equal("1", map["STEAM_COMPAT"]);
        Assert.Equal(Profile, map["USERPROFILE"]);
        Assert.False(map.ContainsKey("SESSIONNAME"));
        Assert.Equal(Derived.Count + 1, result.Count);
        Assert.Equal(7, discarded);
        Assert.Equal(1, unsafeValues);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_MachineValuesWin_PrefixesRemovedFromMachine_SortedWithoutDuplicates()
    {
        var machine = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Path"] = @"C:\Windows",
            ["PATHEXT"] = ".COM;.EXE",
            ["PROCESSOR_ARCHITECTURE"] = "AMD64",
            ["COMPUTERNAME"] = "PC01",
            ["JAVA_HOME"] = @"C:\Java",
            ["DOTNET_ROOT"] = @"C:\dn",
            ["SESSIONNAME"] = "Services",
            ["=ExitCode"] = "00000000",
        };
        KeyValuePair<string, string>[] user =
        [
            new("Path", @"C:\Users\c\bin"),
            new("PATHEXT", ".EXE;.EVIL"),
            new("sessionname", "Console1"),
            new("SESSIONNAME", "Console"),
        ];

        var result = Sanitize(user, machine);
        var map = Map(result);

        Assert.Equal(@"C:\Windows", map["Path"]);
        Assert.Equal(".COM;.EXE", map["PATHEXT"]);
        Assert.Equal("AMD64", map["PROCESSOR_ARCHITECTURE"]);
        Assert.Equal("PC01", map["COMPUTERNAME"]);
        Assert.Equal(@"C:\Java", map["JAVA_HOME"]);
        Assert.False(map.ContainsKey("DOTNET_ROOT"));
        Assert.False(map.ContainsKey("=ExitCode"));

        // Duplicati senza distinzione di maiuscole: l'ultima vince.
        Assert.Equal("Console", map["SESSIONNAME"]);
        Assert.Equal(result.Count, map.Count);
        Assert.Equal(result.Select(v => v.Key).Order(StringComparer.OrdinalIgnoreCase), result.Select(v => v.Key));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_AllowedVariableMissingInUserBlock_NeverTakesMachineValue()
    {
        var machine = new Dictionary<string, string?> { ["SESSIONNAME"] = "Services", ["SystemRoot"] = @"C:\Windows" };

        var result = Sanitize([], machine);

        Assert.DoesNotContain(result, v => v.Key == "SESSIONNAME");
        Assert.Contains(result, v => v.Key == "SystemRoot" && v.Value == @"C:\Windows");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_MachineVariableWithoutValue_Removed()
    {
        var result = Sanitize([new("ProgramW6432", @"C:\Users\Cliente\c")]);

        Assert.DoesNotContain(result, v => v.Key == "ProgramW6432");
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Sanitize_ForbiddenNameInAllowedSet_StillRemoved()
    {
        // Il validatore lo impedisce; il filtro non si fida comunque della configurazione.
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NODE_OPTIONS", "DOTNET_X", "SESSIONNAME" };

        var result = ChildEnvironment.Sanitize(
            [new("NODE_OPTIONS", "x"), new("DOTNET_X", "y"), new("SESSIONNAME", "c")], new Dictionary<string, string?>(), allowed, new Dictionary<string, string>(), out _, out _);

        Assert.Equal([new("SESSIONNAME", "c")], result);
    }

    [Fact]
    [Trait("Req", "SC-07")]
    public void Sanitize_DerivedDictionary_OnlyProfileDerivedNamesUsed()
    {
        var derived = new Dictionary<string, string>(Derived, StringComparer.OrdinalIgnoreCase) { ["Path"] = @"C:\evil" };

        var map = Map(ChildEnvironment.Sanitize([], Machine, UserVariables, derived, out _, out _));

        Assert.Equal(@"C:\Windows\system32;C:\Windows", map["Path"]);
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
