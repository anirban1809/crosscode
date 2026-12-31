using System.Collections.Concurrent;
using System.Text;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;

namespace Crosscode.Core;

/// <summary>
/// Runs the script of one plugin. The script can't reach files, the internet or other programs.
/// All it can do is describe what to show, and ask the app for something.
///
/// In the app this runs in a separate process, see PluginHelper.
/// </summary>
internal sealed class PluginScript
{
    private const string ScriptName = "main.js";
    private const string LibraryName = "library";

    /// <summary>
    /// Leaves only the names that a script has in Crosscode for the Mac, so that a plugin made here works there too.
    /// A later version of the engine can bring new names, and a script doesn't get those by accident either.
    /// The "console" of the Mac shows nothing.
    /// </summary>
    private const string SameAsOnMac = """
        (function () {
          const names = new Set(["AggregateError", "Array", "ArrayBuffer", "Atomics", "BigInt", "BigInt64Array",
            "BigUint64Array", "Boolean", "DataView", "Date", "Error", "EvalError", "FinalizationRegistry",
            "Float16Array", "Float32Array", "Float64Array", "Function", "Infinity", "Int16Array", "Int32Array",
            "Int8Array", "Intl", "Iterator", "JSON", "Map", "Math", "NaN", "Number", "Object", "Promise", "Proxy",
            "RangeError", "ReferenceError", "Reflect", "RegExp", "Set", "String", "Symbol", "SyntaxError", "TypeError",
            "URIError", "Uint16Array", "Uint32Array", "Uint8Array", "Uint8ClampedArray", "WeakMap", "WeakRef",
            "WeakSet", "decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent", "escape", "eval",
            "globalThis", "isFinite", "isNaN", "parseFloat", "parseInt", "undefined", "unescape"]);
          for (const name of Object.getOwnPropertyNames(globalThis)) {
            if (!names.has(name)) {
              delete globalThis[name];
            }
          }
          const silentCalls = ["assert", "clear", "count", "countReset", "debug", "dir", "dirxml", "error", "group",
            "groupCollapsed", "groupEnd", "info", "log", "table", "time", "timeEnd", "timeLog", "trace", "warn"];
          globalThis.console = {};
          for (const name of silentCalls) {
            globalThis.console[name] = () => {};
          }
        })();
        """;

    private readonly Engine engine;
    private readonly Action<PluginReply> send;
    /// <summary>The functions from the end of PluginScriptLibrary. Null until the script has loaded.</summary>
    private JsValue? controls;
    private bool hasFailed;
    /// <summary>Why the script can't be used any more. Null while everything is fine.</summary>
    private string? stopReason;
    /// <summary>The last thing that was shown, as JSON. Null when nothing was shown yet.</summary>
    private string? lastView;

    public PluginScript(Action<PluginReply> send)
    {
        this.send = send;
        // The engine gives a script nothing of .NET unless someone asks for it with AllowClr. Never do that here.
        engine = new Engine(options =>
        {
            // Too many functions inside each other become a normal error, instead of the end of the process.
            options.Constraints.StackOverflowGuard = true;
            options.Json.MaxParseDepth = PluginValue.MaxJsonDepth;
            // The script would wait forever, because it has no second thread that could wake it up.
            options.AgentCanSuspend = false;
            options.EnableModules(new NoModules());
        });
    }

    public void Handle(PluginRequest request)
    {
        if (stopReason is not null)
        {
            send(new PluginReply.Problem(new PluginProblem(stopReason)));
            send(new PluginReply.Handled(request.Id));
            return;
        }
        switch (request.Content)
        {
            case PluginRequestContent.Start start:
                Load(start.Script, start.Request);
                break;
            case PluginRequestContent.Act act:
                Use("act", act.Name, act.Argument.Json());
                break;
            case PluginRequestContent.Change change:
                Use("change", change.Name, change.Value.Json(), TextOrNull(change.Action));
                break;
            case PluginRequestContent.Answer answer:
                Use("answer", answer.Call, answer.Value.Json(), TextOrNull(answer.Problem));
                break;
        }
        // A separate step, because JavaScript first finishes the work that waited for this request.
        Show();
        send(new PluginReply.Handled(request.Id));
    }

    private void Load(string script, string userRequest)
    {
        JsValue? loadedControls = Try(() =>
        {
            engine.Execute(SameAsOnMac, LibraryName);
            JsValue library = engine.Evaluate(PluginScriptLibrary.Source, LibraryName);
            var sendCall = new ClrFunction(engine, "sendCall", (_, values) => SendCall(values));
            var reportProblem = new ClrFunction(engine, "reportProblem", (_, values) => ReportProblem(values));
            return engine.Invoke(library, sendCall, reportProblem);
        });
        Try(() => engine.Evaluate(script, ScriptName));
        if (hasFailed)
        {
            return;
        }
        controls = loadedControls;
        Use("open", userRequest);
        if (hasFailed)
        {
            // Without a definition there is nothing to show.
            controls = null;
        }
    }

    private static JsValue TextOrNull(string? text) => text is null ? JsValue.Null : new JsString(text);

    private JsValue? Use(string name, params JsValue[] arguments)
    {
        if (controls is null)
        {
            return null;
        }
        return Try(() =>
        {
            JsValue result = engine.Invoke(controls.Get(name), controls, arguments);
            // Goes on with everything that waited for this, such as the lines below an "await".
            engine.Advanced.ProcessTasks();
            return result;
        });
    }

    private void Show()
    {
        if (controls is null)
        {
            return;
        }
        hasFailed = false;
        JsValue? view = Use("view");
        if (hasFailed || view is null)
        {
            return;
        }
        string viewJson = view.ToString();
        try
        {
            // Finds wrong values here, so that the app only gets what it can draw.
            PluginBlock.Read(viewJson);
        }
        catch (Exception error) when (error is PluginJsonError or CrosscodeError)
        {
            send(new PluginReply.Problem(new PluginProblem(Explain(error))));
            return;
        }
        ValueList<string> busyActions = ReadTexts(Use("busyActions"));
        lastView = viewJson;
        send(new PluginReply.Show(viewJson, busyActions));
    }

    private static ValueList<string> ReadTexts(JsValue? list)
    {
        return list is JsArray array ? array.Select(item => item.ToString()).ToValueList() : [];
    }

    /// <summary>The library calls this with the number of the call, its name, and its values as JSON.</summary>
    private JsValue SendCall(JsValue[] values)
    {
        int id = (int)values[0].AsNumber();
        PluginValue arguments = ReadArguments(values[2].AsString());
        ValueList<PluginValue> list = arguments is PluginValue.List listValue ? listValue.Values : [];
        send(new PluginReply.Call(id, values[1].AsString(), list));
        return JsValue.Undefined;
    }

    private static PluginValue ReadArguments(string json)
    {
        try
        {
            return PluginValue.ReadJson(json);
        }
        catch (System.Text.Json.JsonException)
        {
            // JavaScript can make text that is not valid, such as half an emoji.
            // The app then says which value is missing.
            return new PluginValue.Nothing();
        }
    }

    // MARK: Problems

    /// <summary>The library calls this with a message and the list of functions that were running.</summary>
    private JsValue ReportProblem(JsValue[] values)
    {
        string message = WithoutPlace(values[0].AsString());
        send(new PluginReply.Problem(new PluginProblem(message, LineIn(values[1].AsString()))));
        return JsValue.Undefined;
    }

    /// <summary>Runs a part of the script. Null when it failed, and then the user has been told.</summary>
    private JsValue? Try(Func<JsValue> work)
    {
        try
        {
            return work();
        }
        catch (JavaScriptException error)
        {
            Report(DescribeError(error), LineOf(error));
        }
        catch (InsufficientExecutionStackException)
        {
            StopScript("The script has too many parts inside each other.");
        }
        catch (OutOfMemoryException)
        {
            StopScript("The script used too much memory.");
        }
        catch (Exception error) when (error is JintException or InvalidOperationException or NotSupportedException)
        {
            StopScript("The script could not go on: " + error.Message);
        }
        return null;
    }

    private void Report(string message, int? line)
    {
        hasFailed = true;
        send(new PluginReply.Problem(new PluginProblem(message, line)));
    }

    /// <summary>
    /// For a problem that the script never hears about. It stopped in the middle of its work, so its
    /// values can be wrong, and an action that was busy would look busy forever.
    /// </summary>
    private void StopScript(string message)
    {
        controls = null;
        stopReason = message + " Open the plugin again to use it.";
        Report(stopReason, null);
        if (lastView is not null)
        {
            send(new PluginReply.Show(lastView, []));
        }
    }

    private static string DescribeError(JavaScriptException error)
    {
        string message;
        try
        {
            message = TypeConverter.ToString(error.Error);
        }
        catch (JavaScriptException)
        {
            // A script can throw anything, also an object that can't be made into text.
            return "The script failed.";
        }
        // JavaScript puts this before every message, and it does not tell the user anything.
        const string usualStart = "Error: ";
        if (message.StartsWith(usualStart, StringComparison.Ordinal))
        {
            message = message[usualStart.Length..];
        }
        return WithoutPlace(message);
    }

    /// <summary>
    /// A typing mistake has its place in the message, and the user sees the line already.
    /// Example: "Unexpected token '}' (main.js:3:16)" becomes "Unexpected token '}'".
    /// </summary>
    private static string WithoutPlace(string message)
    {
        int start = message.LastIndexOf($" ({ScriptName}:", StringComparison.Ordinal);
        return start >= 0 && message.EndsWith(')') ? message[..start] : message;
    }

    private static int? LineOf(JavaScriptException error)
    {
        if (LineIn(error.JavaScriptStackTrace ?? "") is { } line)
        {
            return line;
        }
        // A typing mistake in the script has no list of functions, because nothing has run yet.
        return error.Location.SourceFile == ScriptName ? error.Location.Start.Line : null;
    }

    /// <summary>
    /// Finds the first line of main.js in the list of functions that were running.
    /// Example: "at view (main.js:4:17)" gives 4.
    /// </summary>
    internal static int? LineIn(string stack)
    {
        const string mark = ScriptName + ":";
        int start = stack.IndexOf(mark, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        string digits = string.Concat(stack[(start + mark.Length)..].TakeWhile(char.IsAsciiDigit));
        return int.TryParse(digits, out int line) ? line : null;
    }

    private static string Explain(Exception error)
    {
        if (error is PluginJsonError { Problem: PluginJsonProblem.UnknownValue } unknownValue)
        {
            return $"The view has a \"{unknownValue.LastName}\" that Crosscode does not know.";
        }
        string reason = error is PluginJsonError jsonError ? jsonError.Explanation : error.Message;
        return "The view has a value that Crosscode can't show: " + reason;
    }
}

/// <summary>
/// Refuses "import" with an error that the script can catch. Without this, the engine itself would fail.
/// </summary>
internal sealed class NoModules : IModuleLoader
{
    public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
    {
        return new ResolvedSpecifier(moduleRequest, moduleRequest.Specifier, null, SpecifierType.Bare);
    }

    public Module LoadModule(Engine engine, ResolvedSpecifier resolved)
    {
        throw new JavaScriptException(engine.Intrinsics.TypeError, "A plugin is one file, so it can't import anything.");
    }
}

/// <summary>The part of the app that runs in the separate process.</summary>
public static class PluginHelper
{
    /// <summary>Starts the app as a helper instead of opening its window.</summary>
    public const string Argument = "--run-plugin";

    /// <summary>A script can have many functions inside each other, and each of them needs some of this.</summary>
    private const int StackBytes = 64 * 1024 * 1024;

    private static readonly TimeSpan TimeToFinish = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Reads messages from the app, one per line, until the app closes the connection.
    ///
    /// The script runs on a thread of its own. When it is stuck, this one still notices that the app
    /// has closed, also after a crash. Nobody else would stop the process then.
    /// </summary>
    public static void Run()
    {
        // Not Console.In and Console.Out: Windows would give those another encoding.
        using Stream input = Console.OpenStandardInput();
        using Stream output = Console.OpenStandardOutput();
        using var requests = new BlockingCollection<PluginRequest>();
        // As a background thread, it can't keep the process open.
        var scriptThread = new Thread(() => RunScript(requests, output), StackBytes) { IsBackground = true };
        scriptThread.Start();

        using var reader = new StreamReader(input, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        while (reader.ReadLine() is { } line)
        {
            if (PluginLine.Read<PluginRequest>(line) is { } request)
            {
                requests.Add(request);
            }
        }
        requests.CompleteAdding();
        scriptThread.Join(TimeToFinish);
    }

    private static void RunScript(BlockingCollection<PluginRequest> requests, Stream output)
    {
        try
        {
            var script = new PluginScript(reply => CommandRunner.WriteQuietly(output, PluginLine.Write(reply)));
            foreach (PluginRequest request in requests.GetConsumingEnumerable())
            {
                script.Handle(request);
            }
        }
        catch (Exception)
        {
            // Nothing is safe to do any more, for example without memory. Ending here lets the app tell
            // the user, and keeps Windows from showing a window about a program that crashed.
            Environment.Exit(1);
        }
    }
}
