using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Murasaki.Parsing;
using Murasaki.Runtime;

namespace Murasaki.Compiler;

/// <summary>
/// コンパイルの設定
/// </summary>
public sealed class CompileOptions
{
    /// <summary>生成するアセンブリの名前</summary>
    public string AssemblyName { get; init; } = "AliceScript";

    /// <summary>
    /// 実行可能なアセンブリ (エントリポイントを持つアセンブリ) を生成するかどうか。
    /// true の場合、<see cref="SourcePath"/> がスクリプトのファイルの場所として使用されます。
    /// </summary>
    public bool Executable { get; init; }

    /// <summary>スクリプトのファイルの場所 (include で読み込むファイルの基準になります)</summary>
    public string? SourcePath { get; init; }
}

/// <summary>
/// AliceScript を .NET の IL にコンパイルします
/// </summary>
public static class ScriptCompiler
{
    /// <summary>生成されるクラスの名前</summary>
    public const string ProgramTypeName = "AliceScript.Program";

    /// <summary>スクリプトをコンパイルし、アセンブリのバイト列を返します</summary>
    public static byte[] CompileToImage(ParsedScript script, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(options.AssemblyName), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule(options.AssemblyName);
        var type = module.DefineType(ProgramTypeName, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class);

        var binder = new Binder(script.Settings);
        binder.BindUnit(script.Statements, script);
        var generator = new CodeGen(type, binder, script.FileName, script.Settings, script.Messages, script.ProvenContracts);
        var run = generator.Generate(script.Statements);

        MethodBuilder? main = null;
        if (options.Executable)
        {
            // static int Main(string[] args) => ScriptHost.RunMain(args, Run, sourcePath);
            main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static, typeof(int), new[] { typeof(string[]) });
            var il = main.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ldftn, run);
            il.Emit(OpCodes.Newobj, typeof(CompiledBody).GetConstructor(new[] { typeof(object), typeof(IntPtr) })!);
            il.Emit(OpCodes.Ldstr, options.SourcePath ?? script.FileName);
            il.Emit(OpCodes.Call, typeof(Hosting.ScriptHost).GetMethod(nameof(Hosting.ScriptHost.RunMain))!);
            il.Emit(OpCodes.Ret);
        }
        type.CreateType();

        var metadata = assembly.GenerateMetadata(out var ilStream, out var fieldData);
        var header = new PEHeaderBuilder(imageCharacteristics: options.Executable
            ? Characteristics.ExecutableImage
            : Characteristics.ExecutableImage | Characteristics.Dll);
        var pe = new ManagedPEBuilder(
            header,
            new MetadataRootBuilder(metadata),
            ilStream,
            fieldData,
            entryPoint: main is null ? default : MetadataTokens.MethodDefinitionHandle(main.MetadataToken));
        var blob = new BlobBuilder();
        pe.Serialize(blob);
        return blob.ToArray();
    }

    /// <summary>コンパイルしたアセンブリを読み込み、スクリプトのトップレベルを実行する関数を返します</summary>
    public static CompiledBody Load(byte[] image)
    {
        var context = new ScriptLoadContext();
        using var stream = new MemoryStream(image);
        var assembly = context.LoadFromStream(stream);
        var method = assembly.GetType(ProgramTypeName, throwOnError: true)!.GetMethod(CodeGen.EntryMethodName, BindingFlags.Public | BindingFlags.Static)!;
        return method.CreateDelegate<CompiledBody>();
    }

    /// <summary>スクリプトをコンパイルして読み込みます</summary>
    public static CompiledBody Compile(ParsedScript script) => Load(CompileToImage(script));

    /// <summary>
    /// スクリプトを実行可能なアセンブリとして保存します。
    /// 実行に必要なファイル (murasaki のランタイムなど) も同じディレクトリにコピーされます。
    /// </summary>
    /// <returns>保存したファイルの一覧</returns>
    public static IReadOnlyList<string> SaveExecutable(ParsedScript script, string outputPath, string? sourcePath)
    {
        outputPath = Path.GetFullPath(outputPath);
        if (!outputPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            outputPath += ".dll";
        }
        string directory = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(directory);
        string name = Path.GetFileNameWithoutExtension(outputPath);

        var image = CompileToImage(script, new CompileOptions { AssemblyName = name, Executable = true, SourcePath = sourcePath });
        File.WriteAllBytes(outputPath, image);
        var written = new List<string> { outputPath };

        var version = Environment.Version;
        string runtimeConfig = Path.Combine(directory, name + ".runtimeconfig.json");
        File.WriteAllText(runtimeConfig, $$"""
            {
              "runtimeOptions": {
                "tfm": "net{{version.Major}}.{{version.Minor}}",
                "framework": {
                  "name": "Microsoft.NETCore.App",
                  "version": "{{version.Major}}.{{version.Minor}}.0"
                }
              }
            }
            """);
        written.Add(runtimeConfig);

        // 生成したアセンブリが参照するランタイムをコピーします
        foreach (var dependency in new[] { typeof(Interpreter).Assembly, typeof(Antlr4.Runtime.Parser).Assembly })
        {
            string location = dependency.Location;
            if (string.IsNullOrEmpty(location))
            {
                throw new InvalidOperationException($"{dependency.GetName().Name} の場所が分からないため、コピーできません");
            }
            string destination = Path.Combine(directory, Path.GetFileName(location));
            if (!string.Equals(Path.GetFullPath(location), destination, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(location, destination, overwrite: true);
            }
            written.Add(destination);
        }
        return written;
    }

    /// <summary>
    /// コンパイルしたスクリプトを読み込むためのコンテキスト。
    /// 不要になったスクリプトはアンロードできるようにし、murasaki 自身は読み込み元と同じものを使用します。
    /// </summary>
    private sealed class ScriptLoadContext : AssemblyLoadContext
    {
        private static readonly Assembly s_core = typeof(Interpreter).Assembly;

        public ScriptLoadContext() : base("AliceScript", isCollectible: true) { }

        protected override Assembly? Load(AssemblyName assemblyName)
            => AssemblyName.ReferenceMatchesDefinition(assemblyName, s_core.GetName()) ? s_core : null;
    }
}
