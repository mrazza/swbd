using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Json;
using Switchboard.Abstractions;

namespace Switchboard.Tests;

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
    var tempCtx = new AssemblyLoadContext("temp-missing-ref", isCollectible: true);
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

    // InitializeAsync.
    MethodBuilder initMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.InitializeAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(PluginContext), typeof(JsonElement?), typeof(CancellationToken)]);
    ILGenerator initIl = initMethod.GetILGenerator();
    if (options.InitSignalFilePath is not null) {
      initIl.Emit(OpCodes.Ldstr, options.InitSignalFilePath);
      initIl.Emit(OpCodes.Ldstr, "entered");
      initIl.Emit(
          OpCodes.Call,
          typeof(File).GetMethod(nameof(File.WriteAllText), [typeof(string), typeof(string)])!);
    }

    if (options.InitGateFilePath is not null) {
      Label loopStart = initIl.DefineLabel();
      Label loopEnd = initIl.DefineLabel();
      initIl.MarkLabel(loopStart);
      initIl.Emit(OpCodes.Ldarga_S, (byte)3);
      initIl.Emit(
          OpCodes.Call,
          typeof(CancellationToken).GetMethod(
              nameof(CancellationToken.ThrowIfCancellationRequested))!);
      initIl.Emit(OpCodes.Ldstr, options.InitGateFilePath);
      initIl.Emit(OpCodes.Call, typeof(File).GetMethod(nameof(File.Exists), [typeof(string)])!);
      initIl.Emit(OpCodes.Brtrue, loopEnd);
      initIl.Emit(OpCodes.Ldc_I4, 10);
      initIl.Emit(OpCodes.Call, typeof(Thread).GetMethod(nameof(Thread.Sleep), [typeof(int)])!);
      initIl.Emit(OpCodes.Br, loopStart);
      initIl.MarkLabel(loopEnd);
    }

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

    // ExecuteAsync.
    MethodBuilder execMethod = tb.DefineMethod(
        nameof(IHotkeyPlugin.ExecuteAsync),
        MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final,
        typeof(Task),
        [typeof(ActionInvocation), typeof(CancellationToken)]);
    ILGenerator execIl = execMethod.GetILGenerator();
    if (options.RecordFilePath is not null) {
      // Append "<BindingId>:<Action>:<Phase>\n" to the record file.
      MethodInfo bindingIdGetter =
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.BindingId))!.GetGetMethod()!;
      MethodInfo actionGetter =
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.Action))!.GetGetMethod()!;
      MethodInfo phaseGetter =
          typeof(ActionInvocation).GetProperty(nameof(ActionInvocation.Phase))!.GetGetMethod()!;

      execIl.Emit(OpCodes.Ldstr, options.RecordFilePath);
      execIl.Emit(OpCodes.Ldc_I4_6);
      execIl.Emit(OpCodes.Newarr, typeof(string));

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_0);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(OpCodes.Callvirt, bindingIdGetter);
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_1);
      execIl.Emit(OpCodes.Ldstr, ":");
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_2);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(OpCodes.Callvirt, actionGetter);
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_3);
      execIl.Emit(OpCodes.Ldstr, ":");
      execIl.Emit(OpCodes.Stelem_Ref);

      execIl.Emit(OpCodes.Dup);
      execIl.Emit(OpCodes.Ldc_I4_4);
      execIl.Emit(OpCodes.Ldarg_1);
      execIl.Emit(OpCodes.Callvirt, phaseGetter);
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

    // DisposeAsync.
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
