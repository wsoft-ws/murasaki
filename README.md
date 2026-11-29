# murasaki

The next generation AliceScript interpreter

murasaki は、C# と [ANTLR4](https://www.antlr.org/) で実装された [AliceScript](https://docs.wsoft.ws/products/alice/) の言語処理系です。
AliceScript の公式処理系である [Losetta](https://github.com/WSOFT-Project/Losetta) の文法と振る舞い (エラーコード、組み込み関数の名前など) を参考に、
文法を ANTLR4 の形式文法として定義し直し、抽象構文木を評価するインタプリタとして実装しています。

```cs
print("Hello, World!");

var name = read();
print($"こんにちは、{name}さん！");
```

## 特徴

- 文法を ANTLR4 で定義 ([`AliceScriptLexer.g4`](src/Murasaki.Core/Grammar/AliceScriptLexer.g4) / [`AliceScriptParser.g4`](src/Murasaki.Core/Grammar/AliceScriptParser.g4))
- 構文木を抽象構文木 (AST) に変換してから実行する、木構造インタプリタ
- Losetta と同じエラーコード (`COULDNT_FIND_VARIABLE(0x004)` など) と日本語のエラーメッセージ
- 識別子の大文字・小文字を区別しない、型付き変数、null 許容型、`var` の型推論など、Losetta の言語仕様に準拠
- `Alice.Math`、`Alice.IO`、`Alice.Regex` などの名前空間に、Losetta 互換の名前で標準ライブラリを提供
- C# から簡単に組み込める API (`Interpreter.Execute`、`Interpreter.Call`、`RegisterFunction` など)
- REPL (対話型実行モード) を搭載

## 必要なもの

- .NET SDK 10.0 以降
- Java 11 以降 (ビルド時に ANTLR4 が構文解析器を生成するために使用します。ANTLR4 本体は [Antlr4BuildTasks](https://github.com/kaby76/Antlr4BuildTasks) が自動的に取得します)

## ビルドと実行

```sh
dotnet build
dotnet test
```

```sh
# スクリプトファイルを実行
dotnet run --project src/Murasaki.Cli -- samples/fizzbuzz.alice

# コードを直接実行
dotnet run --project src/Murasaki.Cli -- -e 'print("Hello");'

# REPL を起動
dotnet run --project src/Murasaki.Cli
```

ビルドすると `src/Murasaki.Cli/bin/<構成>/net10.0/murasaki` に実行ファイルが生成されます。

| オプション | 説明 |
|-|-|
| `murasaki <file> [args...]` | スクリプトファイルを実行します。`args` は `Alice.Environment.env_commandlineargs()` で取得できます |
| `murasaki -e <code>` | 指定したコードを実行します |
| `murasaki` | REPL を起動します (標準入力がリダイレクトされている場合は、標準入力をスクリプトとして実行します) |
| `murasaki -i` | 標準入力がリダイレクトされていても REPL を起動します |
| `murasaki -v` | バージョンを表示します |

## プロジェクトの構成

```
src/Murasaki.Core/            言語処理系本体 (ライブラリ)
  Grammar/                    ANTLR4 の字句文法・構文文法
  Parsing/                    前処理・構文解析・抽象構文木の構築
  Ast/                        抽象構文木のノード
  Runtime/                    値・型・スコープ・評価器
  Library/                    標準ライブラリ (Alice, Alice.Math, Alice.IO など)
  Interpreter.cs              公開 API
src/Murasaki.Cli/             コマンドラインインタプリタ (murasaki コマンド)
tests/Murasaki.Tests/         テスト (xUnit)
  Scripts/                    *.alice を実行し、*.out と出力を比較するスクリプトテスト
samples/                      サンプルスクリプト
```

処理の流れは次のとおりです。

1. **前処理** (`Preprocessor`): `#define` / `#if` などの前処理指令を処理し、`#unneed_var` などの設定を取り出します。
2. **字句解析・構文解析** (ANTLR4): `AliceScriptLexer` / `AliceScriptParser` で構文木を作ります。
   `}` とファイル終端の直前には仮想的な `;` が挿入されるため、ブロックの最後の文の `;` は省略できます。
3. **AST の構築** (`AstBuilder`): 構文木を、文字列のエスケープや文字列補間を解決した抽象構文木に変換します。
4. **評価** (`Evaluator`): 抽象構文木を直接たどって実行します。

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
