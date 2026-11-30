# murasaki

The next generation AliceScript compiler

murasaki は、C# と [ANTLR4](https://www.antlr.org/) で実装された [AliceScript](https://docs.wsoft.ws/products/alice/) の言語処理系です。
AliceScript の公式処理系である [Losetta](https://github.com/WSOFT-Project/Losetta) の文法と振る舞い (エラーコード、組み込み関数の名前など) を参考に、
文法を ANTLR4 の形式文法として定義し直し、スクリプトを .NET の IL (中間言語) にコンパイルして実行する処理系として実装しています。
コンパイルしたスクリプトは、`dotnet` コマンドで実行できるアセンブリ (`.dll`) として保存することもできます。

```cs
print("Hello, World!");

var name = read();
print($"こんにちは、{name}さん！");
```

## 特徴

- 文法を ANTLR4 で定義 ([`AliceScriptLexer.g4`](src/Murasaki.Core/Grammar/AliceScriptLexer.g4) / [`AliceScriptParser.g4`](src/Murasaki.Core/Grammar/AliceScriptParser.g4))
- 抽象構文木 (AST) を .NET の IL にコンパイルして実行 (JIT コンパイラによってネイティブコードになります)
- コンパイルしたスクリプトを、`dotnet` コマンドで実行できるアセンブリとして保存可能 (`murasaki -o`)
- Losetta と同じエラーコード (`COULDNT_FIND_VARIABLE(0x004)` など) と日本語のエラーメッセージ
- 識別子の大文字・小文字を区別しない、型付き変数、null 許容型、`var` の型推論など、Losetta の言語仕様に準拠
- `Alice.Math`、`Alice.IO`、`Alice.Regex` などの名前空間に、Losetta 互換の名前で標準ライブラリを提供
- C# から簡単に組み込める API (`Interpreter.Execute`、`Interpreter.Call`、`RegisterFunction` など。`Execute` もコンパイルして実行します)
- REPL (対話型実行モード) を搭載
- SMT ソルバー [Z3](https://github.com/Z3Prover/z3) による契約 (`requires` / `ensures`) と型付きの変数への代入の静的検証 (`murasaki --verify`)

## 必要なもの

- .NET SDK 10.0 以降
- Java 11 以降 (ビルド時に ANTLR4 が構文解析器を生成するために使用します。ANTLR4 本体は [Antlr4BuildTasks](https://github.com/kaby76/Antlr4BuildTasks) が自動的に取得します)

## ビルドと実行

```sh
dotnet build
dotnet test
```

```sh
# スクリプトファイルをコンパイルして実行
dotnet run --project src/Murasaki.Cli -- samples/fizzbuzz.alice

# コードを直接コンパイルして実行
dotnet run --project src/Murasaki.Cli -- -e 'print("Hello");'

# スクリプトを .NET のアセンブリにコンパイルして保存し、dotnet で実行
dotnet run --project src/Murasaki.Cli -- -o out/fizzbuzz.dll samples/fizzbuzz.alice
dotnet out/fizzbuzz.dll

# REPL を起動
dotnet run --project src/Murasaki.Cli
```

ビルドすると `src/Murasaki.Cli/bin/<構成>/net10.0/murasaki` に実行ファイルが生成されます。

| オプション | 説明 |
|-|-|
| `murasaki <file> [args...]` | スクリプトファイルをコンパイルして実行します。`args` は `Alice.Environment.env_commandlineargs()` で取得できます |
| `murasaki -e <code>` | 指定したコードをコンパイルして実行します |
| `murasaki -o <out.dll> <file>` | スクリプトファイルを .NET のアセンブリにコンパイルして保存します (実行はしません) |
| `murasaki -o <out.dll> -e <code>` | 指定したコードを .NET のアセンブリにコンパイルして保存します |
| `murasaki` | REPL を起動します (標準入力がリダイレクトされている場合は、標準入力をスクリプトとして実行します) |
| `murasaki -i` | 標準入力がリダイレクトされていても REPL を起動します |
| `murasaki --verify ...` | 実行・コンパイルの前に契約と型付きの変数への代入を静的に検証し、反例が見つかった項目を警告します ([静的検証](#smt-ソルバーによる静的検証)) |
| `murasaki --verify-all ...` | `--verify` と同様に検証し、すべての検証項目の結果を表示します |
| `murasaki -v` | バージョンを表示します |

オプションはスクリプトファイルより前に指定してください (ファイルより後ろの引数はスクリプトに渡されます)。

### コンパイルしたスクリプトの保存

`-o` (`--output`) を指定すると、スクリプトを実行せずに .NET のアセンブリとして保存します。
出力先のディレクトリには、次のファイルが作られます。

| ファイル | 説明 |
|-|-|
| `<name>.dll` | コンパイルしたスクリプト (エントリポイントを持つアセンブリ) |
| `<name>.runtimeconfig.json` | `dotnet` コマンドで実行するための設定 |
| `Murasaki.Core.dll`、`Antlr4.Runtime.Standard.dll` | 実行時に必要な murasaki のランタイム (値・標準ライブラリなど) |

`dotnet <name>.dll [args...]` で実行できます (実行には .NET ランタイム 10.0 以降が必要です)。
スクリプトの中の `include` / `import` は、実行時にコンパイル元のスクリプトのディレクトリを基準にファイルを読み込みます。

## プロジェクトの構成

```
src/Murasaki.Core/            言語処理系本体 (ライブラリ)
  Grammar/                    ANTLR4 の字句文法・構文文法
  Parsing/                    前処理・構文解析・抽象構文木の構築
  Ast/                        抽象構文木のノード
  Compiler/                   抽象構文木から IL を生成するコンパイラ
  Runtime/                    値・型・スコープ、コンパイル済みコードから呼び出される実行時ヘルパー
  Library/                    標準ライブラリ (Alice, Alice.Math, Alice.IO など)
  Hosting/                    コマンドラインから実行するための補助機能
  Interpreter.cs              公開 API
src/Murasaki.Verification/    SMT ソルバー (Z3) による静的検証 (ライブラリ)
src/Murasaki.Cli/             コマンドライン (murasaki コマンド)
tests/Murasaki.Tests/         テスト (xUnit)
  Scripts/                    *.alice を実行し、*.out と出力を比較するスクリプトテスト
samples/                      サンプルスクリプト
```

処理の流れは次のとおりです。

1. **前処理** (`Preprocessor`): `#define` / `#if` などの前処理指令を処理し、`#unneed_var` などの設定を取り出します。
2. **字句解析・構文解析** (ANTLR4): `AliceScriptLexer` / `AliceScriptParser` で構文木を作ります。
   `}` とファイル終端の直前には仮想的な `;` が挿入されるため、ブロックの最後の文の `;` は省略できます。
3. **AST の構築** (`AstBuilder`): 構文木を、文字列のエスケープや文字列補間を解決した抽象構文木に変換します。
4. **名前の解析** (`Binder`): スコープの構造を解析し、変数を静的に解決できるかどうか、ラムダ式に捕捉される変数はどれかを決定します。
5. **IL の生成** (`CodeGen`): 抽象構文木から IL を生成し、`PersistedAssemblyBuilder` でアセンブリにします。
6. **実行**: 生成したアセンブリをメモリに読み込んで実行します (`-o` の場合はファイルに保存します)。

### コンパイルの方式

AliceScript は動的型付けの言語のため、値は実行時も `AliceValue` として扱い、演算や関数呼び出しは
実行時ヘルパー (`RuntimeOps`) に委譲します。コンパイルによって、構文木をたどる処理や、変数を名前で検索する処理がなくなります。

- AliceScript の関数・メソッド・ラムダ式は、それぞれ1つの静的メソッド `static AliceValue M(Frame)` になります。
- 関数の中の変数は、コンパイル時に解決して IL のローカル変数に置きます。ラムダ式に捕捉される変数は、スコープごとの配列に置いて共有します。
- トップレベルの変数・関数、名前空間のメンバー、インスタンスのフィールドなど、静的に解決できない名前は実行時に解決します。
  解決結果は名前を参照する場所ごとにキャッシュされ、名前の定義が変わるまで再利用されます (`NameSite`)。
- `if`・`while`・`for`・`switch`・`try` などの制御構文は、IL の分岐命令と例外処理ブロックになります。
- エラーが発生した位置と呼び出し履歴は、関数ごとの例外フィルターで記録します。

## SMT ソルバーによる静的検証

`--verify` を指定すると、スクリプトをコンパイルする前に、SMT ソルバー [Z3](https://github.com/Z3Prover/z3) を用いて次の項目を検証します。

| 検証項目 | 内容 |
|-|-|
| 事後条件 (`ensures`) | 関数のすべての `return` で事後条件が成り立つか (事前条件は成り立つものとします) |
| 事前条件 (`requires`) | 呼び出し元で、トップレベルに定義された関数の事前条件が成り立つか |
| 引数の型 | 型付きの引数 (`number x` など) に正しい型の値が渡されるか |
| 代入 | 型付きの変数・`var` の型推論で型が固定された変数・型付きのフィールドに正しい型の値が代入されるか、定数に代入していないか |

```sh
dotnet run --project src/Murasaki.Cli -- --verify samples/verify.alice
```

```
検証警告: verify.alice:17行34列: 関数 `clamp` の事後条件 (ensures): 成り立たない場合があります
    反例: x = NaN, return = NaN
検証警告: verify.alice:24行49列: 関数 `safeDiv` の事後条件 (ensures): 成り立たない場合があります
    反例: a = 7, b = 100, return = 0.07
検証警告: verify.alice:40行5列: 関数 `positive` の事前条件 (requires): 満たされない場合があります
    反例: n = -10
検証警告: verify.alice:48行5列: `number` 型の変数 `total` への代入: 型の異なる値になる場合があります (実行時に TYPE_MISMATCH などのエラーになります)
    反例: total = "合計"
検証結果: verify.alice: 証明 11 件、反例あり 4 件、不明 0 件 (実行時のチェックを省略した事後条件 2 件)
```

検証結果は次の3つのいずれかになります。検証はスクリプトの実行を止めません (警告のみ)。

- **証明**: 常に成り立ちます。副作用のない事後条件は、実行時のチェックを省略してコンパイルします。
- **反例あり**: 成り立たない入力が見つかりました。反例を表示します。
- **条件付き**: 引数によっては成り立ちませんが、スクリプト中の呼び出し (`new` によるコンストラクタの呼び出しを含みます) からはその反例に到達しません。
  型のない引数に想定外の型の値が渡された場合などです。`--verify-all` でだけ表示します。
- **不明**: 証明も反証もできませんでした。実行時のチェックに任せます。

検証は次の方針で行います (`src/Murasaki.Verification`)。

- 値は代数的データ型 `Num(FP64) | Bool | Str | Null | Obj(種類, id)` で表し、`number` は IEEE 754 の倍精度浮動小数点数として扱います。
  そのため、丸め誤差・`NaN`・オーバーフローによる違反も見つかります。演算子の意味は実行時 (`Operators`・`RuntimeOps`) と同じです。
- 関数ごとに記号実行し、`if` などの分岐は経路ごとに追跡します。ループは、ループ内で書き換えられる変数を任意の値にしてから1回だけ解析します。
- 健全性を優先し、追跡できない値 (組み込み関数の戻り値、オブジェクトのメンバー、他の関数から書き換えられるグローバル変数など) は任意の値として扱います。
  そのため、「証明」された項目は実行時にも必ず成り立ちますが、正しいコードでも「不明」になることがあります。
- 他の関数の呼び出しは、呼び出し先の事前条件を検証し、事後条件を仮定して解析します (モジュール単位の検証)。
  事前条件は、スクリプトの外 (C# の `Interpreter.Call` やデリゲート経由) から呼び出される可能性があるため、証明できても実行時のチェックを省略しません。
  ただし、`virtual` の関数や、REPL のように関数を再定義できる場合 (`VerificationOptions.AllowRedeclaration`) は、後から置き換えられる可能性があるため事後条件を仮定しません。
- トップレベルの変数は、関数を呼び出すと (別のファイルや REPL の以前の行で定義された関数から) 書き換えられる可能性があるものとして扱います。
  `print`・`write` に文字列や数値を渡す場合だけは書き換えられないものとします。
- 浮動小数点数の乗除算を含む条件は証明が時間切れになりやすいため、その場合は具体的な値を代入して反例を探します。
- 関数の中の項目は、まず引数を任意の値 (型付きの引数は、その型の任意の値) として検証します。
  反例が見つかった場合は、スクリプト中の呼び出し箇所で渡している値 (呼び出し元の呼び出し元までたどります) でその反例に到達できるかを調べ、
  到達できれば「反例あり」(呼び出し箇所を表示します)、できなければ「条件付き」にします。
  事後条件は関数がすべての入力に対して約束するものなので、呼び出し箇所に関係なく反例を報告します。

C# からは `ScriptVerifier.Verify` で検証できます。`Interpreter.ScriptParsed` を使うと、`Execute` などでコンパイルする前に検証できます。

```cs
using Murasaki.Verification;

var interpreter = new Interpreter();
interpreter.ScriptParsed = parsed =>
{
    foreach (var result in ScriptVerifier.Verify(parsed))
    {
        Console.Error.WriteLine(result);
    }
};
interpreter.ExecuteFile("script.alice");
```

Z3 のネイティブライブラリは NuGet パッケージ `Microsoft.Z3` 4.11.2 に含まれるもの (Windows・Linux・macOS の x64 版) を使用します。
検証を使わない場合 (`Murasaki.Core` だけを参照する場合) や、`-o` で保存したアセンブリの実行には Z3 は不要です。

## C# からの利用

```cs
using Murasaki;
using Murasaki.Runtime;

var interpreter = new Interpreter();

// C# の関数を AliceScript から呼び出せるようにする
interpreter.RegisterFunction("twice", (Func<double, double>)(x => x * 2));
interpreter.RegisterFunction("greet", 1, 1, ctx => new StringValue("Hello, " + ctx.String(0)), nameSpace: "My.Lib");

interpreter.Execute("""
    using My.Lib;
    print(greet("Alice"));
    function add(a, b) { return a + b; }
    """);

// AliceScript の関数を C# から呼び出す
AliceValue result = interpreter.Call("add", 1, 2);       // 3
AliceValue value = interpreter.Evaluate("twice(21)");    // 42
```

スクリプトを IL にコンパイルするだけの API もあります。

```cs
using Murasaki.Compiler;
using Murasaki.Parsing;

var parsed = ScriptParser.Parse(Interpreter.ReadSource("hello.alice"), "hello.alice");
byte[] image = ScriptCompiler.CompileToImage(parsed);                   // アセンブリのバイト列
ScriptCompiler.SaveExecutable(parsed, "out/hello.dll", "hello.alice");  // dotnet で実行できる形で保存
```

`InterpreterOptions` で入出力先を差し替えたり、ファイルや環境変数にアクセスする API (`Alice.IO`、`Alice.Environment`) を無効にしたりできます。

## 言語の概要

murasaki が受理する文法は [`AliceScriptParser.g4`](src/Murasaki.Core/Grammar/AliceScriptParser.g4) に定義されています。主な機能は次のとおりです。
テストスクリプト ([`tests/Murasaki.Tests/Scripts`](tests/Murasaki.Tests/Scripts)) も参考にしてください。

```cs
// 変数 (識別子の大文字・小文字は区別されません)
var x = 10;              // var は初期値の型に固定されます (#type_inference)
number y = 2.5;          // 型指定 (string, number, bool, array, bytes, object, enum, delegate, variable)
string? s = null;        // null 許容型
const PI2 = 6.28;        // 定数

// 関数 (function キーワード・戻り値の型は省略可能)
number function square(number n) { return n * n; }
function greet(name, greeting = "こんにちは") { return $"{greeting}、{name}"; }
function sum(params nums) { return nums.Sum(); }
function swap(ref a, ref b) { var t = a; a = b; b = t; }
function div(a, b) requires(b != 0) ensures(return * b == a) { return a / b; }
command function shout(text) { print(text.ToUpper()); }   // shout "hi"; と呼び出せる
function Twice(this string s) { return s + s; }            // 拡張メソッド: "ab".Twice()

// ラムダ式・デリゲート
var f = (a, b) => a + b;
var g = x => x * 2;
var h = delegate (a) { return a; };

// 制御構文
if (x > 5) { } elif (x > 2) { } else { }
for (var i = 0; i < 10; i++) { }
foreach (var item in [1, 2, 3]) { }
while (true) { break; }
do { } while (false);
switch (x) { case 1: break; default: break; }
try { throw "error"; } catch (e) when (e.ErrorCode == 25) { } finally { }

// クラス
class Animal {
    var name = "";
    Animal(n) { name = n; }                  // コンストラクタ
    virtual function Speak() { return name; }
}
class Dog : Animal {
    override function Speak() { return this.name + ": ワン"; }
}
var pochi = new Dog("ポチ");

// 列挙型・名前空間
enum Color { Red, Green = 5, Blue }
namespace MyApp { function Hello() { return "hi"; } }
using Alice.Math;
print(Math_Sqrt(2));
print(MyApp.Hello());

// 配列と連想配列
var arr = [1, 2, 3];
var dict = ["apple": 100, "banana": 200];
print(arr[^1]);
print(dict["apple"]);
print(arr.Where(n => n > 1).Select(n => n * 10));
```

### 前処理指令

| 指令 | 説明 |
|-|-|
| `#define X` / `#undef X` | シンボルを定義・削除します |
| `#if X` / `#elif X` / `#else` / `#endif` | 条件付きでコードを有効にします (`!`、`&&`、`\|\|` を使用できます) |
| `#unneed_var enable` | `var` なしの代入で変数を定義できるようにします |
| `#type_inference disable` | `var` で宣言した変数の型を固定しないようにします |
| `#fall_through enable` | `switch` で次の `case` に処理を続けるようにします |
| `#check_break_when_case disable` | `case` ブロックが `break` で終わっているかを確認しないようにします |
| `#enable_using` / `#enable_import` / `#enable_include` | `using` / `import` / `include` を許可・禁止します |
| `#include file` | ファイルを読み込みます |
| `#error msg` / `#print msg` | エラーを発生させる / メッセージを表示します |

### 標準ライブラリ

| 名前空間 | 主な関数 |
|-|-|
| `Alice` (常に使用可能) | `print`, `write`, `read`, `exit`, `delay`, `include`, `import`, `string_format`, `typeof`, `Exception` |
| `Alice.Math` | `math_sqrt`, `math_pow`, `math_abs`, `math_round`, `math_max`, `math_isprime`, `math_pi` など |
| `Alice.IO` | `file_read_text`, `file_write_text`, `file_exists`, `directory_create`, `path_combine` など |
| `Alice.Console` | `console_writeline`, `console_readline`, `console_clear` など |
| `Alice.Environment` | `env_commandlineargs`, `env_get_environmentvariable`, `env_os_platform` など |
| `Alice.Diagnostics` | `assert`, `assertequal`, `debug_print` など |
| `Alice.Random` | `rand`, `random_int`, `rand_double`, `guid_new_text` |
| `Alice.Regex` | `regex_ismatch`, `regex_replace`, `regex_split` など |

値には組み込みのメソッド・プロパティがあります (文字列: `Length`, `ToUpper`, `Split`, `Replace`, `Format` など、
配列: `Length`, `Add`, `Remove`, `Where`, `Select`, `OrderBy`, `Sum`, `Join` など、共通: `ToString`, `Type`, `Equals`, `Convert` など)。

## Losetta との互換性

murasaki は Losetta の言語仕様に従うことを目標にしていますが、手書きのパーサーを形式文法に置き換えたことによる違いがあります。

**Losetta と同じ振る舞い**

- `print("{0}+{1}", a, b)` のように、`print` に複数の引数を渡すと最初の引数が書式文字列として扱われます。
- 変数・関数・クラスの名前は、外側のスコープを含めて一意である必要があります (同じ名前を宣言すると `VARIABLE_ALREADY_DEFINED`)。
  識別子は大文字・小文字を区別しないため、`class Account` と `var account` も衝突します。
- `case` ブロックは `break` などで抜ける必要があります (`#check_break_when_case`)。
- `var` で宣言した変数は初期値の型に固定されます (`#type_inference`)。
- `bytes` や `number` などの型名はキーワードであり、変数名には使用できません。

**murasaki での拡張・変更**

- 三項演算子 `a ? b : c`、`?.`、`??=`、名前付き引数 `f(name: value)`、展開 `...arr` を使用できます。
- 演算子の優先順位は C# と同じです (Losetta では `^` が `|` より低く、`&&` と `||` が同じ優先順位でした)。
- 関数宣言は巻き上げられるため、定義より前で呼び出せます。
- 文字列補間の `{}` の中で `"` を使用できます (`$"{"abc".ToUpper()}"`)。
- クラスで `operator_add` などのメソッドを定義すると、演算子として使用できます。

**未実装の機能**

- `goto` / `gosub` とラベル、`readonly(...)` / `lock(...)` ブロック
- `extern` / `#libimport` / `#netimport` による .NET・ネイティブライブラリの読み込み、パッケージ (`.ice`)
- `Alice.Net`、`Alice.Security`、`Alice.Threading`、`Alice.Packaging` などの一部の名前空間

## ライセンス

[MIT License](LICENSE)
