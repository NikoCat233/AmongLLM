using System.Collections;
using Il2CppInterop.Runtime.Attributes;

namespace AmongLLM.GamePlugin;

public sealed partial class BridgeBehaviour
{
    private UnityThreadContext? scriptContext;

    [HideFromIl2Cpp]
    private IEnumerator ExecuteCSharp(CommandWork work, Action<object?> setResult)
    {
        string code = GetString(work.Payload, "code");
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32000) throw new InvalidOperationException("code must contain 1 to 32000 characters.");
        // Compilation does not access Unity and can run off-thread. Invoke the compiled script on Unity's thread.
        var compilation = Task.Run(() => ScriptCompiler.Compile(code, typeof(ScriptGlobals),
            AppDomain.CurrentDomain.GetAssemblies(), "System", "System.Linq", "System.Threading.Tasks", "UnityEngine", "InnerNet"));
        while (!compilation.IsCompleted) yield return null;
        var runner = compilation.GetAwaiter().GetResult();
        using var context = new UnityThreadContext(() => IsWorkCancelled(work));
        scriptContext = context;
        try
        {
            Task<object?> execution = context.Run(() => runner(new ScriptGlobals(this)));
            while (!execution.IsCompleted) yield return null;
            object? value = execution.GetAwaiter().GetResult();
            setResult(new { result = DescribeValue(value, 0) });
        }
        finally { scriptContext = null; }
    }

    public sealed class ScriptGlobals
    {
        public BridgeBehaviour Plugin { get; }
        internal ScriptGlobals(BridgeBehaviour plugin) => Plugin = plugin;
    }
}
