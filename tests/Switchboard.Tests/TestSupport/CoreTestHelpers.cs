using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Switchboard.Abstractions;
using Switchboard.Core.Config;
using Switchboard.Core.Plugins;
using Switchboard.Daemon;

namespace Switchboard.Tests;

internal sealed class CoreSeamScope : IDisposable {
  private readonly Func<string, string?> _origGetEnv = XdgPaths._getEnvironmentVariable;
  private readonly Func<string> _origGetUserProfile = XdgPaths._getUserProfileDirectory;
  private readonly Func<string, string[]> _origGetDirectories = PluginManager._getDirectories;
  private readonly Func<string, string, SearchOption, string[]> _origGetFiles =
      PluginManager._getFiles;
  private readonly TextWriter _origOut = Program._output;
  private readonly TextWriter _origErr = Program._error;
  private readonly Func<ILoggerFactory, string, IInputProvider> _origCreateInputProvider =
      Program._createInputProvider;
  private readonly Func<PosixSignal, Action<PosixSignalContext>, IDisposable>
      _origCreatePosixSignalRegistration = Program._createPosixSignalRegistration;
  private readonly Func<LogLevel, ILoggerFactory> _origCreateLoggerFactory =
      Program._createLoggerFactory;

  public void Dispose() {
    XdgPaths._getEnvironmentVariable = _origGetEnv;
    XdgPaths._getUserProfileDirectory = _origGetUserProfile;
    PluginManager._getDirectories = _origGetDirectories;
    PluginManager._getFiles = _origGetFiles;
    Program._output = _origOut;
    Program._error = _origErr;
    Program._createInputProvider = _origCreateInputProvider;
    Program._createPosixSignalRegistration = _origCreatePosixSignalRegistration;
    Program._createLoggerFactory = _origCreateLoggerFactory;
  }
}

internal sealed class SyntheticPluginOptions {
  public string PluginId { get; init; } = "synthetic";
  public string? PluginName { get; init; }
  public string? RecordFilePath { get; init; }
  public bool ThrowOnCtor { get; init; }
  public bool ThrowOnInit { get; init; }
  public bool ThrowOperationCanceledOnInit { get; init; }
  public bool WaitForCancellationOnInit { get; init; }
  public bool ThrowOnExecute { get; init; }
  public int ExecuteDelayMs { get; init; }
  public bool ThrowOnDispose { get; init; }
  public bool IncludeNonPluginTypes { get; init; }
}

internal static class SyntheticPluginEmitter {
  public static string EmitPluginDll(
      string directory,
      string fileName,
      SyntheticPluginOptions options) {
    Directory.CreateDirectory(directory);
    string dllPath = Path.Combine(directory, fileName);
    string assemblyName = Path.GetFileNameWithoutExtension(fileName);

    var ab = new PersistedAssemblyBuilder(
        new AssemblyName(assemblyName),
        typeof(object).Assembly);
    ModuleBuilder mb = ab.DefineDynamicModule(assemblyName);

    if (options.IncludeNonPluginTypes) {
      DefineNonPluginTypes(mb);
    }

    DefinePluginType(mb, "SyntheticPlugin", options);
    ab.Save(dllPath);
    return dllPath;
  }

  public static string EmitPlainLibraryDll(
      string directory,
      string assemblyName,
      string typeName = "PlainHelper") {
    Directory.CreateDirectory(directory);
    string dllPath = Path.Combine(directory, $"{assemblyName}.dll");

    var ab = new PersistedAssemblyBuilder(
        new AssemblyName(assemblyName),
        typeof(object).Assembly);
    ModuleBuilder mb = ab.DefineDynamicModule(assemblyName);
    TypeBuilder tb = mb.DefineType(typeName, TypeAttributes.Public | TypeAttributes.Class);
    tb.DefineDefaultConstructor(MethodAttributes.Public);
    tb.CreateType();

    ab.Save(dllPath);
    return dllPath;
  }

  public static string EmitPluginWithMissingReferenceDll(
      string directory,
      string fileName,
      string missingDepAssemblyPath,
      string pluginId) {
    Directory.CreateDirectory(directory);
    string dllPath = Path.Combine(directory, fileName);
    string assemblyName = Path.GetFileNameWithoutExtension(fileName);

    // Load the temporary dependency into a collectible context only long enough to reference
    // its type while emitting, then unload and delete it so GetExportedTypes throws
    // ReflectionTypeLoadException with a null entry alongside our valid plugin type.
    var tempCtx = new System.Runtime.Loader.AssemblyLoadContext(
        "temp-missing-ref",
        isCollectible: true);
    try {
      Assembly depAsm = tempCtx.LoadFromAssemblyPath(missingDepAssemblyPath);
      Type depBaseType = depAsm.GetType("MissingBase")!;

      var ab = new PersistedAssemblyBuilder(
          new AssemblyName(assemblyName),
          typeof(object).Assembly);
      ModuleBuilder mb = ab.DefineDynamicModule(assemblyName);

      TypeBuilder broken = mb.DefineType(
          "AAABrokenType",
          TypeAttributes.Public | TypeAttributes.Class,
          depBaseType);
      broken.DefineDefaultConstructor(MethodAttributes.Public);
      broken.CreateType();

      DefinePluginType(
          mb,
          "ZZZValidPlugin",
          new SyntheticPluginOptions {
            PluginId = pluginId,
          });
      ab.Save(dllPath);
    } finally {
      tempCtx.Unload();
    }

    return dllPath;
  }

  private static void DefineNonPluginTypes(ModuleBuilder mb) {
    // 1. Abstract class implementing IHotkeyPlugin (triggers type.IsAbstract).
    TypeBuilder abs = mb.DefineType(
        "A_AbstractPlugin",
        TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class);
    abs.AddInterfaceImplementation(typeof(IHotkeyPlugin));
    abs.CreateType();

    // 2. Public outer class with public nested class (nested type has IsPublic == false).
    TypeBuilder outer = mb.DefineType(
        "B_OuterHost",
        TypeAttributes.Public | TypeAttributes.Class);
    outer.DefineDefaultConstructor(MethodAttributes.Public);
    TypeBuilder nested = outer.DefineNestedType(
        "NestedPlugin",
        TypeAttributes.NestedPublic | TypeAttributes.Class);
    nested.AddInterfaceImplementation(typeof(IHotkeyPlugin));
    ImplementEmptyPluginMembers(nested, "nested");
    nested.CreateType();
    outer.CreateType();

    // 3. Public class NOT implementing IHotkeyPlugin.
    TypeBuilder plain = mb.DefineType(
        "C_NotAPlugin",
        TypeAttributes.Public | TypeAttributes.Class);
    plain.DefineDefaultConstructor(MethodAttributes.Public);
    plain.CreateType();

    // 4. Public class implementing IHotkeyPlugin WITHOUT a parameterless constructor.
    TypeBuilder noCtor = mb.DefineType(
        "D_NoDefaultCtorPlugin",
        TypeAttributes.Public | TypeAttributes.Class);
    noCtor.AddInterfaceImplementation(typeof(IHotkeyPlugin));
    ConstructorBuilder paramCtor = noCtor.DefineConstructor(
        MethodAttributes.Public,
        CallingConventions.Standard,
        [typeof(string)]);
    ILGenerator ctorIl = paramCtor.GetILGenerator();
    ctorIl.Emit(OpCodes.Ldarg_0);
    ctorIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
    ctorIl.Emit(OpCodes.Ret);
    ImplementEmptyPluginMembers(noCtor, "no-ctor");
    noCtor.CreateType();
  }

  private static void DefinePluginType(
      ModuleBuilder mb,
      string typeName,
      SyntheticPluginOptions options) {
    TypeBuilder tb = mb.DefineType(
        typeName,
        TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
    tb.AddInterfaceImplementation(typeof(IHotkeyPlugin));

    ConstructorBuilder ctor = tb.DefineConstructor(
        MethodAttributes.Public,
        CallingConventions.Standard,
        Type.EmptyTypes);
    ILGenerator ctorIl = ctor.GetILGenerator();
    ctorIl.Emit(OpCodes.Ldarg_0);
    ctorIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
    if (options.ThrowOnCtor) {
      ctorIl.Emit(OpCodes.Ldstr, "Synthetic ctor failure");
      ctorIl.Emit(
          OpCodes.Newobj,
          typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
      ctorIl.Emit(OpCodes.Throw);
    } else {
      ctorIl.Emit(OpCodes.Ret);
    }

    DefineStringPropertyGetter(tb, nameof(IHotkeyPlugin.Id), options.PluginId);
    DefineStringPropertyGetter(
        tb,
        nameof(IHotkeyPlugin.Name),
        options.PluginName ?? $"Synthetic {options.PluginId}");
    DefineVersionPropertyGetter(tb);

    // InitializeAsync
    MethodBuilder initMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.InitializeAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(PluginContext), typeof(JsonElement?), typeof(CancellationToken)]);
    ILGenerator initIl = initMethod.GetILGenerator();
    if (options.WaitForCancellationOnInit) {
      initIl.Emit(OpCodes.Ldc_I4, -1);
      initIl.Emit(OpCodes.Ldarg_3);
      initIl.Emit(
          OpCodes.Call,
          typeof(Task).GetMethod(nameof(Task.Delay), [typeof(int), typeof(CancellationToken)])!);
      initIl.Emit(OpCodes.Ret);
    } else if (options.ThrowOperationCanceledOnInit) {
      initIl.Emit(OpCodes.Ldstr, "Synthetic canceled init");
      initIl.Emit(
          OpCodes.Newobj,
          typeof(OperationCanceledException).GetConstructor([typeof(string)])!);
      initIl.Emit(OpCodes.Throw);
    } else if (options.ThrowOnInit) {
      initIl.Emit(OpCodes.Ldstr, "Synthetic init failure");
      initIl.Emit(
          OpCodes.Newobj,
          typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
      initIl.Emit(OpCodes.Throw);
    } else {
      initIl.Emit(
          OpCodes.Call,
          typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetGetMethod()!);
      initIl.Emit(OpCodes.Ret);
    }

    // ExecuteAsync
    MethodBuilder execMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.ExecuteAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(ActionInvocation), typeof(CancellationToken)]);
    ILGenerator execIl = execMethod.GetILGenerator();
    if (options.RecordFilePath is not null) {
      // File.AppendAllText(path, string.Concat(BindingId, ":", Action, ":", Phase.ToString(), "\n"))
      execIl.Emit(OpCodes.Ldstr, options.RecordFilePath);
      execIl.Emit(OpCodes.Ldc_I4_6);
      execIl.Emit(OpCodes.Newarr, typeof(string));

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_0);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(
          OpCodes.Callvirt,
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.BindingId))!.GetGetMethod()!);
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_1);
      execIl.Emit(OpCodes.Ldstr, ":");
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_2);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(
          OpCodes.Callvirt,
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.Action))!.GetGetMethod()!);
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_3);
      execIl.Emit(OpCodes.Ldstr, ":");
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_4);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(
          OpCodes.Callvirt,
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.Phase))!.GetGetMethod()!);
      execIl.Emit(OpCodes.Box, typeof(TriggerPhase));
      execIl.Emit(OpCodes.Callvirt, typeof(object).GetMethod(nameof(object.ToString))!);
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_5);
      execIl.Emit(OpCodes.Ldstr, "\n");
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(
          OpCodes.Call,
          typeof(string).GetMethod(nameof(string.Concat), [typeof(string[])])!);
      execIl.Emit(
          OpCodes.Call,
          typeof(File).GetMethod(nameof(File.AppendAllText), [typeof(string), typeof(string)])!);
    }

    if (options.ThrowOnExecute) {
      execIl.Emit(OpCodes.Ldstr, "Synthetic execute failure");
      execIl.Emit(
          OpCodes.Newobj,
          typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
      execIl.Emit(OpCodes.Throw);
    } else if (options.ExecuteDelayMs > 0) {
      execIl.Emit(OpCodes.Ldc_I4, options.ExecuteDelayMs);
      execIl.Emit(OpCodes.Call, typeof(Task).GetMethod(nameof(Task.Delay), [typeof(int)])!);
      execIl.Emit(OpCodes.Ret);
    } else {
      execIl.Emit(
          OpCodes.Call,
          typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetGetMethod()!);
      execIl.Emit(OpCodes.Ret);
    }

    // DisposeAsync
    MethodBuilder disposeMethod = tb.DefineMethod(
        nameof(IAsyncDisposable.DisposeAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(ValueTask),
        Type.EmptyTypes);
    ILGenerator disposeIl = disposeMethod.GetILGenerator();
    if (options.ThrowOnDispose) {
      disposeIl.Emit(OpCodes.Ldstr, "Synthetic dispose failure");
      disposeIl.Emit(
          OpCodes.Newobj,
          typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
      disposeIl.Emit(OpCodes.Throw);
    } else {
      disposeIl.Emit(
          OpCodes.Call,
          typeof(ValueTask).GetProperty(nameof(ValueTask.CompletedTask))!.GetGetMethod()!);
      disposeIl.Emit(OpCodes.Ret);
    }

    tb.CreateType();
  }

  private static void ImplementEmptyPluginMembers(TypeBuilder tb, string id) {
    DefineStringPropertyGetter(tb, nameof(IHotkeyPlugin.Id), id);
    DefineStringPropertyGetter(tb, nameof(IHotkeyPlugin.Name), id);
    DefineVersionPropertyGetter(tb);

    MethodBuilder initMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.InitializeAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(PluginContext), typeof(JsonElement?), typeof(CancellationToken)]);
    ILGenerator initIl = initMethod.GetILGenerator();
    initIl.Emit(
        OpCodes.Call,
        typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetGetMethod()!);
    initIl.Emit(OpCodes.Ret);

    MethodBuilder execMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.ExecuteAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(ActionInvocation), typeof(CancellationToken)]);
    ILGenerator execIl = execMethod.GetILGenerator();
    execIl.Emit(
        OpCodes.Call,
        typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetGetMethod()!);
    execIl.Emit(OpCodes.Ret);

    MethodBuilder disposeMethod = tb.DefineMethod(
        nameof(IAsyncDisposable.DisposeAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(ValueTask),
        Type.EmptyTypes);
    ILGenerator disposeIl = disposeMethod.GetILGenerator();
    disposeIl.Emit(
        OpCodes.Call,
        typeof(ValueTask).GetProperty(nameof(ValueTask.CompletedTask))!.GetGetMethod()!);
    disposeIl.Emit(OpCodes.Ret);
  }

  private static void DefineStringPropertyGetter(TypeBuilder tb, string name, string value) {
    PropertyBuilder prop = tb.DefineProperty(name, PropertyAttributes.None, typeof(string), null);
    MethodBuilder getter = tb.DefineMethod(
        $"get_{name}",
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final |
        MethodAttributes.SpecialName | MethodAttributes.HideBySig,
        typeof(string),
        Type.EmptyTypes);
    ILGenerator il = getter.GetILGenerator();
    il.Emit(OpCodes.Ldstr, value);
    il.Emit(OpCodes.Ret);
    prop.SetGetMethod(getter);
  }

  private static void DefineVersionPropertyGetter(TypeBuilder tb) {
    PropertyBuilder prop = tb.DefineProperty(
        nameof(IHotkeyPlugin.Version),
        PropertyAttributes.None,
        typeof(Version),
        null);
    MethodBuilder getter = tb.DefineMethod(
        $"get_{nameof(IHotkeyPlugin.Version)}",
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final |
        MethodAttributes.SpecialName | MethodAttributes.HideBySig,
        typeof(Version),
        Type.EmptyTypes);
    ILGenerator il = getter.GetILGenerator();
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(
        OpCodes.Newobj,
        typeof(Version).GetConstructor([typeof(int), typeof(int), typeof(int)])!);
    il.Emit(OpCodes.Ret);
    prop.SetGetMethod(getter);
  }
}

internal sealed class HermeticInputProvider : IInputProvider {
  public sealed record RecordedSession(IReadOnlyList<SwallowRule> SwallowRules);

  private readonly Channel<(InputEvent Event, TaskCompletionSource<bool> Handled)> _events =
      Channel.CreateUnbounded<(InputEvent, TaskCompletionSource<bool>)>();
  private readonly ConcurrentQueue<RecordedSession> _sessions = new();
  private readonly SemaphoreSlim _sessionSignal = new(0);

  public IReadOnlyList<InputDeviceInfo> Devices { get; set; } = [];
  public Func<IReadOnlyList<SwallowRule>, InputEventHandler, CancellationToken, Task>?
      CustomRunAsync { get; set; }
  public List<RecordedSession> RecordedSessions => [.. _sessions];
  public int SessionCount => _sessions.Count;

  public IReadOnlyList<InputDeviceInfo> EnumerateDevices() => Devices;

  public async Task RunAsync(
      IReadOnlyList<SwallowRule> swallowRules,
      InputEventHandler onEvent,
      CancellationToken cancellationToken) {
    _sessions.Enqueue(new RecordedSession([.. swallowRules]));
    _sessionSignal.Release();

    if (CustomRunAsync is not null) {
      await CustomRunAsync(swallowRules, onEvent, cancellationToken).ConfigureAwait(false);
      return;
    }

    while (!cancellationToken.IsCancellationRequested) {
      (InputEvent ev, TaskCompletionSource<bool> handled) =
          await _events.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
      bool swallowed = onEvent(in ev);
      handled.TrySetResult(swallowed);
    }
  }

  public async Task WaitForSessionCountAsync(int expectedCount, TimeSpan timeout) {
    DateTime deadline = DateTime.UtcNow + timeout;
    while (_sessions.Count < expectedCount) {
      TimeSpan remaining = deadline - DateTime.UtcNow;
      if (remaining <= TimeSpan.Zero || !await _sessionSignal.WaitAsync(remaining)) {
        break;
      }
    }

    Assert.True(
        _sessions.Count >= expectedCount,
        $"Expected at least {expectedCount} sessions, got {_sessions.Count}.");
  }

  public async Task<bool> PushEventAndWaitHandledAsync(InputEvent ev, TimeSpan timeout) {
    var handled = new TaskCompletionSource<bool>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    await _events.Writer.WriteAsync((ev, handled)).ConfigureAwait(false);
    return await handled.Task.WaitAsync(timeout).ConfigureAwait(false);
  }

  public ValueTask DisposeAsync() {
    _events.Writer.TryComplete();
    _sessionSignal.Dispose();
    return ValueTask.CompletedTask;
  }
}
