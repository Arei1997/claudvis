using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace ClaudeBuddy
{
    // Decides whether a PowerShell command only looks things up, so it can run without asking.
    // It lists what is allowed, not what is forbidden: anything it doesn't recognise goes to the user.
    public static class LookOnly
    {
        static readonly HashSet<string> Lookups = Names(
            "Get-NetIPAddress Get-NetIPConfiguration Get-NetAdapter Get-NetAdapterStatistics Get-NetConnectionProfile Get-NetRoute"
            + " Get-NetTCPConnection Get-DnsClientServerAddress Get-Volume Get-PSDrive Get-Disk Get-PhysicalDisk Get-Partition"
            + " Get-Process Get-Service Get-CimInstance Get-ComputerInfo Get-TimeZone Get-Culture Get-HotFix Get-Printer"
            + " Get-PnpDevice Get-AppxPackage Get-StartApps Get-LocalUser Get-ScheduledTask Get-MpComputerStatus Get-Location"
            + " Get-ChildItem Get-Item Test-Path");

        static readonly HashSet<string> Shaping = Names(
            "Where-Object Select-Object Sort-Object Measure-Object Group-Object ForEach-Object Format-Table Format-List"
            + " Out-String ConvertTo-Json Write-Output Get-Date");

        static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "?", "Where-Object" }, { "where", "Where-Object" }, { "%", "ForEach-Object" }, { "foreach", "ForEach-Object" },
            { "select", "Select-Object" }, { "sort", "Sort-Object" }, { "measure", "Measure-Object" }, { "group", "Group-Object" },
            { "ft", "Format-Table" }, { "fl", "Format-List" }, { "echo", "Write-Output" }, { "write", "Write-Output" },
            { "gci", "Get-ChildItem" }, { "ls", "Get-ChildItem" }, { "dir", "Get-ChildItem" }, { "gi", "Get-Item" },
            { "ps", "Get-Process" }, { "gps", "Get-Process" }, { "gsv", "Get-Service" }, { "gcim", "Get-CimInstance" }, { "gip", "Get-NetIPConfiguration" }
        };

        // Windows tools, with the only arguments that may be used. Others can change things, such as "ipconfig /release".
        static readonly Dictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ipconfig", "(/all)?" }, { "hostname", "" }, { "whoami", "(/(user|groups|priv|all))?" }, { "systeminfo", "" }, { "getmac", "" },
            { "tasklist", "(/(v|svc))?" }, { "netstat", @"(-[abfnoqrs]+( |$))*" }, { "arp", "-a" }, { "net", "statistics (workstation|server)" }, { "driverquery", "" },
            { "netsh", "wlan show (interfaces|networks)" }, { "nvidia-smi", "" },
            { "ping", @"(-n [1-9] )?[A-Za-z0-9][A-Za-z0-9.\-]*( -n [1-9])?" },
            { "Test-Connection", @"(-(ComputerName|TargetName) )?[A-Za-z0-9][A-Za-z0-9.\-]*( -Count [1-9])?( -Quiet)?" }
        };

        // These reach other computers, or set variables by name.
        static readonly string[] BlockedOptions = { "ComputerName", "CN", "CimSession", "Session", "Credential", "OutVariable", "OV", "PipelineVariable", "PV" };

        // Other environment variables can hold passwords and keys.
        static readonly HashSet<string> Folders = Names("USERPROFILE USERNAME COMPUTERNAME APPDATA LOCALAPPDATA TEMP TMP ProgramFiles ProgramData SystemRoot SystemDrive windir PUBLIC OneDrive");

        static readonly HashSet<Type> Harmless = new HashSet<Type>
        {
            typeof(ScriptBlockAst), typeof(NamedBlockAst), typeof(StatementBlockAst), typeof(PipelineAst), typeof(CommandExpressionAst),
            typeof(ScriptBlockExpressionAst), typeof(StringConstantExpressionAst), typeof(ConstantExpressionAst), typeof(ExpandableStringExpressionAst),
            typeof(BinaryExpressionAst), typeof(ParenExpressionAst), typeof(SubExpressionAst), typeof(ArrayExpressionAst), typeof(ArrayLiteralAst),
            typeof(HashtableAst), typeof(IndexExpressionAst), typeof(MemberExpressionAst), typeof(IfStatementAst), typeof(MergingRedirectionAst)
        };

        public static bool Allows(string command)
        {
            Token[] tokens;
            ParseError[] errors;
            ScriptBlockAst script = Parser.ParseInput(command ?? "", out tokens, out errors);
            if (errors.Length > 0 || script.ScriptRequirements != null) return false;
            return script.FindAll(a => a is PipelineAst, true).Any() && script.FindAll(a => true, true).All(IsHarmless);
        }

        static bool IsHarmless(Ast a)
        {
            var command = a as CommandAst;
            if (command != null) return IsLookup(command);
            var option = a as CommandParameterAst;
            if (option != null) return Tools.ContainsKey(((CommandAst)option.Parent).GetCommandName() ?? "") || !BlockedOptions.Any(b => b.StartsWith(option.ParameterName, StringComparison.OrdinalIgnoreCase));
            var variable = a as VariableExpressionAst;
            if (variable != null) return !variable.Splatted && IsReadable(variable.VariablePath);
            var set = a as AssignmentStatementAst;
            if (set != null)
            {
                var to = set.Left as VariableExpressionAst;
                return to != null && to.VariablePath.IsUnqualified && !Is(to.VariablePath.UserPath, "PSDefaultParameterValues");
            }
            var type = a as TypeExpressionAst;
            if (type != null)
                return Is(type.TypeName.FullName, "math") // Reading a property such as [Environment]::OSVersion is fine; calling a method such as Exit isn't.
                    || (type.Parent.GetType() == typeof(MemberExpressionAst) && Regex.IsMatch(type.TypeName.FullName, @"^(System\.)?(Environment|DateTime)$", RegexOptions.IgnoreCase));
            // The type name inside "[int]$x" and the like; attributes such as ValidateScript are a different kind of node.
            var convert = a as ConvertExpressionAst;
            if (convert != null) return Regex.IsMatch(convert.Type.TypeName.FullName, "^(int|long|double|decimal|string|pscustomobject|ordered)$", RegexOptions.IgnoreCase);
            if (a is TypeConstraintAst) return a.Parent is ConvertExpressionAst;
            var call = a as InvokeMemberExpressionAst;
            if (call != null) return call.Static ? call.Expression is TypeExpressionAst : call.Member is StringConstantExpressionAst && Is(((StringConstantExpressionAst)call.Member).Value, "ToString");
            var unary = a as UnaryExpressionAst;
            if (unary != null) return unary.TokenKind == TokenKind.Not || unary.TokenKind == TokenKind.Exclaim || unary.TokenKind == TokenKind.Minus;
            var file = a as FileRedirectionAst;
            if (file != null) return file.Location is VariableExpressionAst && Is(((VariableExpressionAst)file.Location).VariablePath.UserPath, "null");
            return Harmless.Contains(a.GetType());
        }

        static bool IsLookup(CommandAst c)
        {
            string name = c.GetCommandName();
            if (name == null) return false;
            var args = c.CommandElements.Skip(1).ToList();
            string tool = Regex.Replace(name, @"\.exe$", "", RegexOptions.IgnoreCase), pattern;
            if (Tools.TryGetValue(tool, out pattern))
                return args.All(x => x is StringConstantExpressionAst || x is ConstantExpressionAst || x is CommandParameterAst)
                    && Regex.IsMatch(string.Join(" ", args.Select(x => x.Extent.Text)), "^(" + pattern + ")$", RegexOptions.IgnoreCase);
            if (Is(tool, "findstr")) return IsFilter(c, args);
            if (Is(name, "Select-String") || Is(name, "sls")) return IsTextFilter(c, args);

            string full;
            if (Aliases.TryGetValue(name, out full)) name = full;
            // "ForEach-Object Delete" calls a method by name, so it may only be given script blocks, which are checked like the rest.
            if (Is(name, "ForEach-Object"))
                return args.Count > 0 && args.All(x => x is ScriptBlockExpressionAst || (x is CommandParameterAst && Regex.IsMatch(((CommandParameterAst)x).ParameterName, "^(begin|process|end)$", RegexOptions.IgnoreCase)));
            return Shaping.Contains(name) || (Lookups.Contains(name) && args.All(IsPlain));
        }

        // findstr may filter what's piped to it, but not open files.
        static bool IsFilter(CommandAst c, List<CommandElementAst> args)
        {
            var pipe = c.Parent as PipelineAst;
            var words = args.OfType<StringConstantExpressionAst>().Select(x => x.Value).ToList();
            return pipe != null && pipe.PipelineElements[0] != c && words.Count == args.Count
                && words.Count(w => !w.StartsWith("/")) == 1 && words.Where(w => w.StartsWith("/")).All(w => Regex.IsMatch(w, "^/[bceilnrvx]$", RegexOptions.IgnoreCase));
        }

        // Select-String opens any files piped to it, so it may only follow a tool that prints text.
        static bool IsTextFilter(CommandAst c, List<CommandElementAst> args)
        {
            var pipe = c.Parent as PipelineAst;
            var source = pipe == null ? null : pipe.PipelineElements[0] as CommandAst;
            return source != null && pipe.PipelineElements.Count > 1 && pipe.PipelineElements[1] == c
                && Tools.ContainsKey(Regex.Replace(source.GetCommandName() ?? "", @"\.exe$", "", RegexOptions.IgnoreCase))
                && args.Count(x => !(x is CommandParameterAst)) == 1
                && args.All(x => x is StringConstantExpressionAst || (x is CommandParameterAst && ((CommandParameterAst)x).Argument == null
                    && Regex.IsMatch(((CommandParameterAst)x).ParameterName, "^(Pattern|SimpleMatch|CaseSensitive|NotMatch|AllMatches)$", RegexOptions.IgnoreCase)));
        }

        // What a lookup is pointed at has to be readable here: ordinary words and local folders, not other computers or special drives.
        static bool IsPlain(CommandElementAst e)
        {
            if (e is CommandParameterAst)
            {
                var value = ((CommandParameterAst)e).Argument;
                return value == null || IsPlain(value);
            }
            var list = e as ArrayLiteralAst;
            if (list != null) return list.Elements.All(IsPlain);
            var text = e as StringConstantExpressionAst;
            if (text != null) return IsLocal(text.Value);
            var mixed = e as ExpandableStringExpressionAst;
            if (mixed != null) return IsLocal(mixed.Value) && mixed.NestedExpressions.All(n => n is VariableExpressionAst && IsPlain(n));
            var variable = e as VariableExpressionAst;
            if (variable != null) return IsFolder(variable.VariablePath) || Regex.IsMatch(variable.VariablePath.UserPath, "^(true|false|HOME)$", RegexOptions.IgnoreCase);
            return e is ConstantExpressionAst;
        }

        public static bool IsLocal(string s)
        {
            if (Regex.IsMatch(s, @"^\s*[\\/]{2}|Win32_(Product|Environment)\b", RegexOptions.IgnoreCase)) return false; // Asking for Win32_Product makes Windows repair every app.
            string rest = Regex.Replace(s, @"^[A-Za-z]:(?=[\\/]|$)|\$env:|=\s*'[A-Za-z]:'", "", RegexOptions.IgnoreCase);
            return !rest.Contains(":");
        }

        static bool IsReadable(System.Management.Automation.VariablePath v)
        {
            return v.IsUnqualified || IsFolder(v);
        }

        static bool IsFolder(System.Management.Automation.VariablePath v)
        {
            return v.IsDriveQualified && Is(v.DriveName, "env") && Folders.Contains(v.UserPath.Substring(4));
        }

        static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static HashSet<string> Names(string list) { return new HashSet<string>(list.Split(' '), StringComparer.OrdinalIgnoreCase); }
    }
}
