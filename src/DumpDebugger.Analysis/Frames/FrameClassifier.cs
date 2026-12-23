using System.Text;
using System.Text.RegularExpressions;
using DumpDebugger.Core.Contracts;
using Microsoft.Diagnostics.Runtime;

namespace DumpDebugger.Analysis.Frames;

/// <summary>
/// Splits stack frames into app / framework / runtime and renders the short display form the UI
/// leads with (<c>InventoryCache.TryReserve(Sku, int)</c>, not
/// <c>Contoso.Orders.InventoryCache.TryReserve(Contoso.Orders.Sku, Int32)</c>). Runtime helper
/// frames such as <c>InlinedCallFrame</c> are never "where a thread is": that was the v1 bug
/// this exists to fix.
/// </summary>
public static partial class FrameClassifier
{
    private static readonly string[] FrameworkPrefixes =
        ["System.", "Microsoft.", "Internal.", "Windows.", "MS.", "Interop", "netstandard", "mscorlib", "WindowsBase",
         "PresentationCore", "PresentationFramework", "PresentationUI", "PresentationBuildTasks", "DynamicClass", "<CrtImplementationDetails>"];

    /// <summary>
    /// Widely used third-party libraries. They aren't the user's code, so their threads and frames
    /// must not read as "the app is stuck here": a Serilog sink pump, a Hangfire worker or the Redis
    /// multiplexer's reader parks by design, and a finding that points at them is a false lead.
    /// Matched against the module name and the type name, with a trailing dot (or an exact match).
    /// </summary>
    private static readonly string[] LibraryPrefixes =
    [
        "Serilog", "NLog", "log4net", "Polly", "StackExchange.Redis", "Npgsql", "Dapper", "MySqlConnector", "MySql.Data", "Oracle.", "MongoDB.",
        "Pomelo.", "Azure.", "Amazon.", "AWSSDK", "Google.", "Grpc.", "OpenTelemetry", "Datadog.", "NewRelic.", "Elastic.", "Sentry", "App.Metrics",
        "Hangfire", "Quartz", "MassTransit", "RabbitMQ.", "Confluent.", "NServiceBus", "Rebus", "Orleans", "Akka", "Newtonsoft.", "MessagePack",
        "protobuf-net", "ProtoBuf", "Autofac", "Castle.", "Ninject", "SimpleInjector", "Lamar", "MediatR", "AutoMapper", "FluentValidation", "Refit",
        "RestSharp", "Flurl", "Swashbuckle", "NSwag", "HotChocolate", "GraphQL", "Ocelot", "Yarp", "Duende.", "IdentityServer4", "IdentityModel",
        "Steeltoe", "Nito.", "Humanizer", "CsvHelper", "ClosedXML", "DocumentFormat.OpenXml", "EPPlus", "OfficeOpenXml", "SixLabors.", "SkiaSharp",
        "Lucene.", "Bogus", "Mono.", "Topshelf", "ServiceStack", "Marten", "Wolverine", "JasperFx", "Lucene", "EasyNetQ", "Consul", "Winton.",
    ];

    public static StackFrame Classify(ClrStackFrame frame, bool isTop, SourceLocator? sources)
    {
        if (frame.Kind != ClrStackFrameKind.ManagedMethod || frame.Method is null)
        {
            string name = (frame.FrameName ?? "runtime frame").TrimStart('.');
            return new StackFrame($"[{name}]", null, FrameKind.Runtime, null, null, null, null, false);
        }

        ClrMethod method = frame.Method;
        string typeName = method.Type?.Name ?? "";
        string? module = ModuleName(method.Type?.Module);
        FrameKind kind = KindOf(typeName, module, method.Signature);
        string display = Display(method);

        int? il = null;
        SourceLocation source = default;
        try
        {
            // Below the top frame the IP is a return address; step back into the call instruction.
            ulong ip = isTop || frame.InstructionPointer == 0 ? frame.InstructionPointer : frame.InstructionPointer - 1;
            int offset = method.GetILOffset(ip);
            if (offset >= 0)
            {
                il = offset;
                if (kind == FrameKind.App && sources is not null)
                {
                    source = sources.Locate(method, offset);
                }
            }
        }
        catch
        {
            // IL offsets are best-effort; a frame without one still renders.
        }

        return new StackFrame(display, $"{typeName}.{method.Name}", kind, module, il, source.File, source.Line, IsWaitFrame(typeName, method.Name), source.Path);
    }

    public static FrameKind KindOf(string? typeName, string? module, string? signature = null)
    {
        if (string.IsNullOrEmpty(typeName))
        {
            return signature?.StartsWith("DynamicClass", StringComparison.Ordinal) == true ? FrameKind.Framework : FrameKind.Runtime;
        }

        if (module is not null && FrameworkPrefixes.Any(p => IsNamed(module, p, StringComparison.OrdinalIgnoreCase)))
        {
            return FrameKind.Framework;
        }

        if ((module is not null && IsLibrary(module)) || IsLibrary(typeName))
        {
            return FrameKind.Framework;
        }

        return FrameworkPrefixes.Any(p => IsNamed(typeName, p, StringComparison.Ordinal)) ? FrameKind.Framework : FrameKind.App;
    }

    /// <summary>Whether <paramref name="name"/> (a module or a full type name) belongs to a well-known third-party library.</summary>
    public static bool IsLibrary(string name) => LibraryPrefixes.Any(p => IsNamed(name, p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="name"/> is <paramref name="prefix"/> or something inside it: <c>Interop+Kernel32</c> is in <c>Interop</c>, <c>InteropServices</c> isn't.</summary>
    private static bool IsNamed(string name, string prefix, StringComparison comparison) =>
        name.StartsWith(prefix, comparison)
        && (name.Length == prefix.Length || prefix[^1] is '.' or '-' || name[prefix.Length] is '.' or '`' or '+');

    public static bool IsAppType(string? typeName, ClrModule? module) =>
        typeName is not null && KindOf(typeName, ModuleName(module)) == FrameKind.App;

    public static string? ModuleName(ClrModule? module) =>
        string.IsNullOrEmpty(module?.Name) ? null : Path.GetFileNameWithoutExtension(module.Name);

    public static bool IsWaitFrame(string typeName, string? method) => method is not null && (
        (typeName == "System.Threading.Monitor" && method is "Enter" or "Enter_Slowpath" or "ReliableEnter" or "TryEnter" or "Wait")
        || method is "WaitOneNoCheck" or "WaitAnyMultiple" or "SpinThenBlockingWait" or "InternalWaitCore"
        || (typeName == "System.Threading.Thread" && method is "Sleep" or "Join")
        || (method == "Poll" && (typeName.StartsWith("System.", StringComparison.Ordinal) || typeName.StartsWith("Interop", StringComparison.Ordinal))));

    /// <summary>Short, human display for a method: last namespace segment, compiler-generated names unwrapped, C# keyword param types.</summary>
    public static string Display(ClrMethod method)
    {
        (string typePart, string methodPart) = Unwrap(method.Type?.Name ?? "", method.Name ?? "?");
        string parameters = ShortParameters(method.Signature);
        return $"{typePart}.{methodPart}({parameters})";
    }

    /// <summary>An async state machine type (<c>Contoso.RatesClient+&lt;GetRateAsync&gt;d__1</c>) as its method: <c>RatesClient.GetRateAsync</c>.</summary>
    public static string AsyncMethodName(string stateMachineType)
    {
        (string typePart, string methodPart) = Unwrap(stateMachineType, "MoveNext");
        return $"{typePart}.{methodPart.Replace(" (async)", "")}";
    }

    /// <summary>Display without parameters, for titles: <c>CheckoutService.Commit</c>.</summary>
    public static string DisplayName(ClrMethod method)
    {
        (string typePart, string methodPart) = Unwrap(method.Type?.Name ?? "", method.Name ?? "?");
        return $"{typePart}.{methodPart}";
    }

    public static string ShortTypeName(string? fullName)
    {
        if (string.IsNullOrEmpty(fullName))
        {
            return "?";
        }

        (string typePart, _) = Unwrap(fullName, "");

        // Generic args belong to the outer type; ignore those of a compiler-generated nested type.
        int cg = fullName.IndexOf("+<", StringComparison.Ordinal);
        string generic = GenericSuffix(cg > 0 ? fullName[..cg] : fullName);
        return Alias(typePart) + generic;
    }

    private static (string Type, string Method) Unwrap(string typeName, string methodName)
    {
        List<string> nested = SplitNested(StripGenerics(typeName));
        List<string> kept = new();
        string suffix = "";
        foreach ((string part, int index) in nested.Select((p, i) => (p, i)))
        {
            string name = index == 0 ? LastSegment(part) : part;
            Match asyncMatch = AsyncStateMachine().Match(name);
            if (asyncMatch.Success)
            {
                // <ProcessRequests>d__236.MoveNext → ProcessRequests (async)
                Match inner = LocalFunction().Match(asyncMatch.Groups[1].Value);
                methodName = inner.Success ? inner.Groups[1].Value : asyncMatch.Groups[1].Value;
                suffix = " (async)";
                continue;
            }

            if (name.StartsWith("<>c", StringComparison.Ordinal))
            {
                continue; // closure / lambda cache classes
            }

            kept.Add(name);
        }

        Match lambda = Lambda().Match(methodName);
        if (lambda.Success)
        {
            methodName = $"{lambda.Groups[1].Value} lambda";
        }
        else
        {
            Match local = LocalFunction().Match(methodName);
            if (local.Success)
            {
                methodName = local.Groups[1].Value;
            }
        }

        if (methodName.StartsWith('<') && methodName.EndsWith(">$", StringComparison.Ordinal) || methodName == "<Main>")
        {
            methodName = methodName.Trim('<', '>', '$'); // top-level statements: <Main>$ → Main
        }

        if (methodName == ".ctor")
        {
            methodName = "ctor";
        }

        return (kept.Count > 0 ? string.Join('.', kept) : "?", methodName + suffix);
    }

    private static string ShortParameters(string? signature)
    {
        if (signature is null)
        {
            return "";
        }

        int open = signature.LastIndexOf('(');
        int close = signature.LastIndexOf(')');
        if (open < 0 || close <= open + 1)
        {
            return "";
        }

        string inner = signature[(open + 1)..close];
        return string.Join(", ", SplitTopLevel(inner).Select(ShortParameter));
    }

    private static string ShortParameter(string p)
    {
        p = p.Trim();
        bool byRef = p.EndsWith(" ByRef", StringComparison.Ordinal);
        if (byRef)
        {
            p = p[..^6];
        }

        string name = Alias(LastSegment(StripGenerics(p)).Replace('+', '.'));
        string generic = GenericSuffix(p);
        return (byRef ? "ref " : "") + name + generic;
    }

    private static string GenericSuffix(string typeName)
    {
        int lt = typeName.IndexOf('<');
        if (lt < 0 || !typeName.EndsWith('>'))
        {
            return "";
        }

        IEnumerable<string> args = SplitTopLevel(typeName[(lt + 1)..^1]).Select(a => Alias(LastSegment(StripGenerics(a.Trim())).Replace('+', '.')) + GenericSuffix(a.Trim()));
        return "<" + string.Join(",", args) + ">";
    }

    private static string Alias(string t) => t.EndsWith("[]", StringComparison.Ordinal) ? Alias(t[..^2]) + "[]" : t switch
    {
        "Int32" => "int",
        "Int64" => "long",
        "Int16" => "short",
        "UInt32" => "uint",
        "UInt64" => "ulong",
        "Byte" => "byte",
        "Boolean" => "bool",
        "String" => "string",
        "Object" => "object",
        "Double" => "double",
        "Single" => "float",
        "Char" => "char",
        "Void" => "void",
        "Decimal" => "decimal",
        "__Canon" => "T",
        _ => t,
    };

    /// <summary>
    /// Drops generic argument lists (<c>Task&lt;Int32&gt;</c>, <c>Task`1[[...]]</c>) but keeps
    /// compiler-generated names, which start a name part with '&lt;' (<c>&lt;Main&gt;d__0</c>).
    /// Array brackets (<c>Byte[]</c>) are kept.
    /// </summary>
    private static string StripGenerics(string name)
    {
        StringBuilder sb = new(name.Length);
        int i = 0;
        while (i < name.Length)
        {
            char c = name[i];
            if (c == '`')
            {
                i++;
                while (i < name.Length && char.IsDigit(name[i]))
                {
                    i++;
                }

                if (i < name.Length && name[i] == '[' && i + 1 < name.Length && name[i + 1] == '[')
                {
                    i = SkipBalanced(name, i, '[', ']');
                }

                continue;
            }

            if (c == '<')
            {
                int end = SkipBalanced(name, i, '<', '>');
                bool atPartStart = sb.Length == 0 || sb[^1] is '+' or '.' or '<';
                if (atPartStart)
                {
                    sb.Append(name, i, end - i);
                }

                i = end;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static int SkipBalanced(string s, int start, char open, char close)
    {
        int depth = 0;
        for (int i = start; i < s.Length; i++)
        {
            if (s[i] == open)
            {
                depth++;
            }
            else if (s[i] == close && --depth == 0)
            {
                return i + 1;
            }
        }

        return s.Length;
    }

    private static List<string> SplitNested(string typeName)
    {
        List<string> parts = new();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < typeName.Length; i++)
        {
            switch (typeName[i])
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    depth--;
                    break;
                case '+' when depth == 0:
                    parts.Add(typeName[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(typeName[start..]);
        return parts;
    }

    private static IEnumerable<string> SplitTopLevel(string s)
    {
        int depth = 0;
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            switch (s[i])
            {
                case '<' or '[' or '(':
                    depth++;
                    break;
                case '>' or ']' or ')':
                    depth--;
                    break;
                case ',' when depth == 0:
                    yield return s[start..i];
                    start = i + 1;
                    break;
            }
        }

        if (start < s.Length)
        {
            yield return s[start..];
        }
    }

    private static string LastSegment(string name)
    {
        // Don't split inside compiler-generated names like <Main>d__0 or <<Invoke>g__X|1_0>d.
        int depth = 0;
        int cut = -1;
        for (int i = 0; i < name.Length; i++)
        {
            switch (name[i])
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    depth--;
                    break;
                case '.' when depth == 0:
                    cut = i;
                    break;
            }
        }

        return cut >= 0 ? name[(cut + 1)..] : name;
    }

    [GeneratedRegex(@"^<(.+)>d(__\d+)?$")]
    private static partial Regex AsyncStateMachine();

    [GeneratedRegex(@"^<(.+)>b__[\d_]+$")]
    private static partial Regex Lambda();

    [GeneratedRegex(@"g__([^|]+)\|")]
    private static partial Regex LocalFunction();
}
