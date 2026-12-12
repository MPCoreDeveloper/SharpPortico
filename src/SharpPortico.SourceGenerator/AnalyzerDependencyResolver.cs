using System.Collections.Generic;

using System;
using System.IO;
using System.Reflection;

namespace SharpPortico.Generator;

internal static class AnalyzerDependencyResolver
{
    // S9422 asks for System.Threading.Lock, which the netstandard2.0 surface this analyzer is compiled against
    // does not have: Roslyn loads an analyzer from its netstandard2.0 asset, so `object` is the lock type every
    // compiler host it runs in can carry. Suppressed at the field with the reason, not project-wide, because
    // every other finding the rule would raise is still worth failing the build over.
#pragma warning disable S9422 // System.Threading.Lock does not exist on netstandard2.0.
    private static readonly object Sync = new();
#pragma warning restore S9422
    /// <summary>
    /// The assemblies the analyzer's own folder carries for its reader.
    /// </summary>
    /// <remarks>
    /// Microsoft.OpenApi 3.x's <c>netstandard2.0</c> asset needs System.Text.Json, which a compiler host running
    /// on .NET Framework (Visual Studio) does not have - so the list is the closure the package ships beside the
    /// analyzer, not the single assembly that used to need resolving. It is deliberately explicit: an assembly
    /// added to the package without being added here fails to load with a message naming the file, which is a
    /// better failure than a silently different version.
    /// </remarks>
    private static readonly HashSet<string> AnalyzerDependencies = new(StringComparer.Ordinal)
    {
        "Microsoft.OpenApi",
        "SharpYaml",
        "System.Text.Json",
        "System.Text.Encodings.Web",
        "Microsoft.Bcl.AsyncInterfaces",
        "System.Buffers",
        "System.Memory",
        "System.Numerics.Vectors",
        "System.Runtime.CompilerServices.Unsafe",
        "System.Threading.Tasks.Extensions",
        "System.IO.Pipelines",
        "System.Collections.Immutable",
    };


    private static bool _hooked;

    public static void EnsureHooked()
    {
        if (_hooked) return;
        lock (Sync)
        {
            if (_hooked) return;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
            _hooked = true;
        }
    }

    private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
    {
        var name = new AssemblyName(args.Name).Name;
        if (name is null) return null;
        if (!AnalyzerDependencies.Contains(name)) return null;
        var dir = Path.GetDirectoryName(typeof(AnalyzerDependencyResolver).Assembly.Location);
        if (string.IsNullOrEmpty(dir)) return null;
        var candidate = Path.Combine(dir, name + ".dll");
        return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
    }
}
