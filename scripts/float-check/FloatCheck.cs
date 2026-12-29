// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// float の演算の結果を、丸めないまま次へ渡している所を数える(FloatCheck.csproj の説明)。
//   FloatCheck <UnityEngine.CoreModule.dll> <ソースのフォルダ>... [--fix <直すファイルの名前の一部>]
// 出力は 1 行 1 件: <ファイル>:<行>\t<メソッド>\t<種類>\t<式>。--fix は、その場所に (float) を書き足す。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Iroca.FloatCheck {
    internal static class Program {
        // 中で float の演算を 2 つ以上重ねる(途中を丸めない)、よその関数。Core では使わず、1 演算ごとに丸める自前の関数を使う。
        private static readonly HashSet<string> s_unrounded = new HashSet<string> {
            "UnityEngine.Mathf.Lerp", "UnityEngine.Mathf.LerpUnclamped", "UnityEngine.Mathf.InverseLerp", "UnityEngine.Mathf.SmoothStep",
            "UnityEngine.Mathf.Repeat", "UnityEngine.Mathf.PingPong", "UnityEngine.Mathf.DeltaAngle", "UnityEngine.Mathf.LerpAngle",
            "UnityEngine.Mathf.MoveTowards", "UnityEngine.Color.RGBToHSV", "UnityEngine.Color.HSVToRGB", "UnityEngine.Color.Lerp",
            "UnityEngine.Color.LerpUnclamped", "UnityEngine.Color32.Lerp", "UnityEngine.Vector2.Distance", "UnityEngine.Vector3.Distance",
            "UnityEngine.Vector2.Dot", "UnityEngine.Vector3.Dot", "UnityEngine.Vector2.Lerp", "UnityEngine.Vector3.Lerp",
        };
        private static readonly HashSet<string> s_unroundedProperties = new HashSet<string> {
            "UnityEngine.Color.grayscale", "UnityEngine.Vector2.magnitude", "UnityEngine.Vector2.sqrMagnitude",
            "UnityEngine.Vector3.magnitude", "UnityEngine.Vector3.sqrMagnitude", "UnityEngine.Vector2.normalized", "UnityEngine.Vector3.normalized",
        };

        private sealed class Hit {
            public SyntaxNode Node;
            public string Kind;
            public bool Compound;
        }

        private static int Main(string[] args) {
            var dirs = new List<string>();
            string unity = null, fix = null;
            for (int i = 0; i < args.Length; i++) {
                if (args[i] == "--fix") {
                    fix = args[++i];
                } else if (unity == null) {
                    unity = args[i];
                } else {
                    dirs.Add(args[i]);
                }
            }
            var options = new CSharpParseOptions(LanguageVersion.CSharp9);
            var trees = dirs.SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories)).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => {
                    using var s = File.OpenRead(f);
                    return CSharpSyntaxTree.ParseText(SourceText.From(s), options, f);
                }).ToList();
            var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
                .Where(p => !Path.GetFileName(p).StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
                .Append(unity).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
            var compilation = CSharpCompilation.Create("FloatCheck", trees, refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0) {
                // 型が分からない式は数え落とすので、コンパイルできないまま「0 件」と言わない。
                foreach (var e in errors.Take(10)) {
                    Console.Error.WriteLine(e);
                }
                return 2;
            }
            int total = 0;
            var sb = new StringBuilder();
            foreach (var tree in trees) {
                var model = compilation.GetSemanticModel(tree);
                var hits = Find(tree.GetRoot(), model);
                total += hits.Count;
                foreach (var h in hits) {
                    int line = tree.GetLineSpan(h.Node.Span).StartLinePosition.Line + 1;
                    string text = string.Join(" ", h.Node.ToString().Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                    sb.Append(tree.FilePath.Replace('\\', '/')).Append(':').Append(line).Append('\t').Append(MethodOf(h.Node)).Append('\t')
                      .Append(h.Kind).Append('\t').Append(text.Length > 110 ? text.Substring(0, 110) + "…" : text).Append('\n');
                }
                if (fix != null && hits.Count > 0 && tree.FilePath.Replace('\\', '/').Contains(fix, StringComparison.Ordinal)) {
                    Rewrite(tree, hits);
                }
            }
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.Write(sb);
            Console.Error.WriteLine($"{total} 件");
            return total == 0 ? 0 : 1;
        }

        private static bool IsFloat(ITypeSymbol t) => t != null && t.SpecialType == SpecialType.System_Single;

        private static bool IsArithmetic(SyntaxKind k) => k == SyntaxKind.AddExpression || k == SyntaxKind.SubtractExpression
            || k == SyntaxKind.MultiplyExpression || k == SyntaxKind.DivideExpression || k == SyntaxKind.ModuloExpression;

        private static List<Hit> Find(SyntaxNode root, SemanticModel model) {
            var hits = new List<Hit>();
            foreach (var node in root.DescendantNodes()) {
                switch (node) {
                    case BinaryExpressionSyntax b when IsArithmetic(b.Kind()) && IsFloat(model.GetTypeInfo(b).Type)
                                                       && !model.GetConstantValue(b).HasValue: {
                            string kind = Consumer(b, model);
                            if (kind != null) {
                                hits.Add(new Hit { Node = b, Kind = kind });
                            }
                            break;
                        }
                    case AssignmentExpressionSyntax a when !a.IsKind(SyntaxKind.SimpleAssignmentExpression)
                                                           && IsFloat(model.GetTypeInfo(a.Left).Type) && IsRegister(a.Left, model):
                        hits.Add(new Hit { Node = a, Kind = "compound", Compound = true });
                        break;
                    case InvocationExpressionSyntax inv when model.GetSymbolInfo(inv).Symbol is IMethodSymbol m
                                                             && s_unrounded.Contains(m.ContainingType.ToDisplayString() + "." + m.Name):
                        hits.Add(new Hit { Node = inv, Kind = "external" });
                        break;
                    case MemberAccessExpressionSyntax ma when model.GetSymbolInfo(ma).Symbol is IPropertySymbol p
                                                              && s_unroundedProperties.Contains(p.ContainingType.ToDisplayString() + "." + p.Name):
                        hits.Add(new Hit { Node = ma, Kind = "external" });
                        break;
                    case CastExpressionSyntax c when model.GetTypeInfo(c).Type?.ToDisplayString() == "UnityEngine.Color32"
                                                     && model.GetTypeInfo(c.Expression).Type?.ToDisplayString() == "UnityEngine.Color":
                        hits.Add(new Hit { Node = c, Kind = "external" });
                        break;
                }
            }
            return hits;
        }

        // レジスターに置かれうる(= 代入しても丸まらない)書き先: ローカル変数と引数。out・ref の引数も、呼び出しが展開されると
        // 呼び出し側のローカル変数そのものになりうるので数える。
        private static bool IsRegister(ExpressionSyntax left, SemanticModel model) {
            var s = model.GetSymbolInfo(left).Symbol;
            return s is ILocalSymbol || s is IParameterSymbol;
        }

        // 丸めないまま渡している先の種類。丸まる所(明示の (float)・フィールド・配列・ポインタの先への代入)なら null。
        private static string Consumer(ExpressionSyntax e, SemanticModel model) {
            SyntaxNode n = e;
            while (true) {
                var parent = n.Parent;
                switch (parent) {
                    case ParenthesizedExpressionSyntax:
                    case CheckedExpressionSyntax:
                    case PrefixUnaryExpressionSyntax:
                        n = parent;
                        continue;
                    case ConditionalExpressionSyntax c when c.Condition != n:
                        n = parent;
                        continue;
                    case CastExpressionSyntax c:
                        return IsFloat(model.GetTypeInfo(c).Type) ? null : "cast";
                    case AssignmentExpressionSyntax a when a.Right == n:
                        if (!a.IsKind(SyntaxKind.SimpleAssignmentExpression)) {
                            return "operand";
                        }
                        return !IsFloat(model.GetTypeInfo(a.Left).Type) ? "convert" : IsRegister(a.Left, model) ? "local" : null;
                    case EqualsValueClauseSyntax v:
                        return v.Parent is VariableDeclaratorSyntax d && model.GetDeclaredSymbol(d) is IFieldSymbol f && IsFloat(f.Type) ? null : "local";
                    case InitializerExpressionSyntax i when i.IsKind(SyntaxKind.ArrayInitializerExpression):
                        return null;
                    case ArgumentSyntax arg:
                        if (arg.Parent?.Parent is BaseObjectCreationExpressionSyntax made
                            && model.GetTypeInfo(made).Type?.ToDisplayString() is "UnityEngine.Color" or "UnityEngine.Vector2" or "UnityEngine.Vector3" or "UnityEngine.Vector4") {
                            return null;     // 引数をそのままフィールドへ書くだけの組み立て
                        }
                        return "argument";
                    case ReturnStatementSyntax:
                    case ArrowExpressionClauseSyntax:
                    case LambdaExpressionSyntax:
                        return "return";
                    case BinaryExpressionSyntax b:
                        return IsArithmetic(b.Kind()) ? "operand" : "compare";
                    case InterpolationSyntax:
                        return null;         // 診断の文字
                    default:
                        return "other:" + parent.Kind();
                }
            }
        }

        private static string MethodOf(SyntaxNode n) {
            foreach (var a in n.Ancestors()) {
                switch (a) {
                    case MethodDeclarationSyntax m: return m.Identifier.Text;
                    case ConstructorDeclarationSyntax c: return c.Identifier.Text;
                    case PropertyDeclarationSyntax p: return p.Identifier.Text;
                    case OperatorDeclarationSyntax o: return "operator" + o.OperatorToken.Text;
                }
            }
            return "-";
        }

        private static bool Redundant(ParenthesizedExpressionSyntax p) =>
            p.Expression is CastExpressionSyntax c && c.Type.ToString() == "float" && c.Expression is ParenthesizedExpressionSyntax
            && (p.Parent is BinaryExpressionSyntax || p.Parent is CastExpressionSyntax || p.Parent is ArgumentSyntax);

        // 見つけた所に (float) を書き足す。式の並びは変えない(.NET の結果は 1 ビットも変わらない)。
        private static void Rewrite(SyntaxTree tree, List<Hit> hits) {
            var byNode = hits.Where(h => h.Kind != "external").ToDictionary(h => h.Node, h => h);
            var root = tree.GetRoot().ReplaceNodes(byNode.Keys, (original, now) => {
                var h = byNode[original];
                if (h.Compound) {
                    var a = (AssignmentExpressionSyntax)now;
                    string op = a.OperatorToken.Text.TrimEnd('=');
                    string right = a.Right is BinaryExpressionSyntax || a.Right is ConditionalExpressionSyntax ? $"({a.Right})" : a.Right.ToString();
                    return SyntaxFactory.ParseExpression($"{a.Left.WithoutTrivia()} = (float)({a.Left.WithoutTrivia()} {op} {right})").WithTriviaFrom(now);
                }
                string body = now.WithoutLeadingTrivia().WithoutTrailingTrivia().ToFullString();
                return SyntaxFactory.ParseExpression("(float)(" + body + ")").WithTriviaFrom(now);
            });
            // ((float)(x)) → (float)(x)。キャストはどの演算より先に結び付くので意味は変わらない(後ろに . や [ が続く所は除く)。
            root = root.ReplaceNodes(root.DescendantNodes().OfType<ParenthesizedExpressionSyntax>().Where(Redundant),
                (original, now) => ((ParenthesizedExpressionSyntax)now).Expression.WithTriviaFrom(now));
            var encoding = tree.GetText().Encoding ?? new UTF8Encoding(false);
            File.WriteAllText(tree.FilePath, root.ToFullString(), encoding);
        }
    }
}
