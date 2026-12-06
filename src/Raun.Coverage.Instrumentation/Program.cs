using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Raun.Coverage.Instrumentation;

internal static class Program
{
    private static void Main(string[] args)
    {
        var directory = args[0];
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
            .WithPreprocessorSymbols(File.ReadAllLines(Path.Combine(directory, "defines")));
        var trees = File.ReadAllLines(Path.Combine(directory, "sources")).Select(path =>
        {
            using var stream = File.OpenRead(path);
            return CSharpSyntaxTree.ParseText(SourceText.From(stream, checksumAlgorithm: SourceHashAlgorithm.Sha256), options, path);
        }).ToArray();
        var compilation = CSharpCompilation.Create("Instrumentation", trees,
            File.ReadAllLines(Path.Combine(directory, "references")).Select(path => MetadataReference.CreateFromFile(path)));
        var originals = new List<string>();
        var replacements = new List<string>();
        foreach (var tree in trees)
        {
            var root = tree.GetRoot();
            if (root.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)
                || root.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.LineDirectiveTrivia) || t.IsKind(SyntaxKind.LineSpanDirectiveTrivia))) { continue; }
            var returns = root.DescendantNodes().Where(n => n is
                ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax } or ReturnStatementSyntax).ToArray();
            var decisions = root.DescendantNodes().OfType<IfStatementSyntax>().Where(s => s.Else is null && !s.ContainsDirectives).ToArray();
            var model = compilation.GetSemanticModel(tree);
            var text = tree.GetText();
            var output = new StringBuilder();
            // Directive paths are not C# string literals (backslashes are literal).
            if (tree.FilePath.Contains('"', StringComparison.Ordinal)) { continue; }
            var path = "\"" + tree.FilePath + "\"";
            var fileId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tree.FilePath)));
            var probes = new ShortCircuitProbes(root, model, fileId, path);
            var checksum = Convert.ToHexString(text.GetChecksum().AsSpan());
            output.AppendLine(CultureInfo.InvariantCulture, $"#pragma checksum {path} \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"");
            var edges = "\"" + tree.FilePath + ".raun-edges\"";
            output.AppendLine(CultureInfo.InvariantCulture, $"#pragma checksum {edges} \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"");
            output.AppendLine(CultureInfo.InvariantCulture, $"#line 1 {path}");
            var edits = new List<(int Start, int End, Action Emit)>();
            var nullChecks = new StringBuilder();
            var guardType = "__RaunNullGuards_" + fileId;
            foreach (var statement in root.DescendantNodes().OfType<ExpressionStatementSyntax>())
            {
                if (statement.ContainsDirectives || statement.Expression is not InvocationExpressionSyntax call
                    || (call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression) is not SimpleNameSyntax called
                    || called.Identifier.ValueText is not ("ThrowIfNull" or "ThrowIfNullOrEmpty" or "ThrowIfNegative")
                    || model.GetSymbolInfo(call).Symbol is not IMethodSymbol { IsStatic: true, Parameters.Length: 2 } method
                    || method.Locations.Any(l => l.IsInSource)) { continue; }
                var parameter = (method.ContainingType.ToDisplayString(), method.Name) switch
                {
                    ("System.ArgumentNullException", "ThrowIfNull") when method.Parameters[0].Type.SpecialType == SpecialType.System_Object
                        => "[global::System.Diagnostics.CodeAnalysis.NotNull] object? argument",
                    ("System.ArgumentException", "ThrowIfNullOrEmpty") => "[global::System.Diagnostics.CodeAnalysis.NotNull] string? argument",
                    ("System.ArgumentOutOfRangeException", "ThrowIfNegative") => "T value",
                    _ => null,
                };
                if (parameter is null) { continue; }
                var name = "Check" + call.SpanStart.ToString(CultureInfo.InvariantCulture);
                var position = called.Identifier.GetLocation().GetLineSpan().StartLinePosition;
                edits.Add((statement.SpanStart, statement.Span.End, () =>
                {
                    var span = statement.GetLocation().GetLineSpan();
                    output.AppendLine(CultureInfo.InvariantCulture, $"#line ({span.StartLinePosition.Line + 1}, {span.StartLinePosition.Character + 1}) - ({span.EndLinePosition.Line + 1}, {span.EndLinePosition.Character}) 1 {path}");
                    output.Append("global::").Append(guardType).Append('.').Append(name);
                    if (called is GenericNameSyntax generic) { output.Append(generic.TypeArgumentList.ToString()); }
                    output.Append(call.ArgumentList.ToString()).AppendLine(";");
                    var argument = method.Parameters[0].Name;
                    nullChecks.Append("internal static void ").Append(name).Append(method.IsGenericMethod ? "<T>" : "").Append('(').Append(parameter)
                        .Append(", [global::System.Runtime.CompilerServices.CallerArgumentExpression(\"").Append(argument).Append("\")] string? paramName = null)")
                        .Append(method.IsGenericMethod ? " where T : global::System.Numerics.INumberBase<T>" : "").AppendLine(" {");
                    nullChecks.Append("try { global::").Append(method.ContainingType.ToDisplayString()).Append('.').Append(method.Name)
                        .Append('(').Append(argument).AppendLine(", paramName); } catch (global::System.Exception) {");
                    EmitEdge(nullChecks, edges, position, 0);
                    nullChecks.AppendLine("#line hidden").AppendLine("throw; }");
                    EmitEdge(nullChecks, edges, position, 1);
                    nullChecks.AppendLine("#line hidden").AppendLine("}");
                }));
            }
            foreach (var decision in decisions.Reverse())
            {
                if (model.GetConstantValue(decision.Condition).HasValue) { continue; }
                var location = decision.IfKeyword.GetLocation().GetLineSpan().StartLinePosition;
                var body = decision.Statement.Span;
                edits.Add((body.Start, body.Start, () =>
                {
                    output.AppendLine("#line hidden").AppendLine("{");
                    EmitEdge(output, edges, location, 0);
                }));
                edits.Add((body.End, body.End, () =>
                {
                    output.AppendLine("#line hidden").AppendLine("} else {");
                    EmitEdge(output, edges, location, 1);
                    output.AppendLine("#line hidden").AppendLine("}");
                }));
            }
            foreach (var site in returns)
            {
                var method = site.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                if (method is null || method.ContainsDirectives) { continue; }
                var expression = site is ArrowExpressionClauseSyntax arrow ? arrow.Expression : ((ReturnStatementSyntax)site).Expression;
                if (expression is not (ConditionalExpressionSyntax or SwitchExpressionSyntax) && expression?.IsKind(SyntaxKind.CoalesceExpression) != true) { continue; }
                var symbol = model.GetDeclaredSymbol(method);
                if (symbol is null || symbol.ReturnsByRef || symbol.ReturnsByRefReadonly
                    || !SymbolEqualityComparer.Default.Equals(symbol, model.GetEnclosingSymbol(expression.SpanStart))) { continue; }
                var returnType = symbol.ReturnType;
                if (symbol.IsAsync)
                {
                    if (returnType is not INamedTypeSymbol { TypeArguments.Length: 1 } task ||
                        task.OriginalDefinition.ToDisplayString() is not ("System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")) { continue; }
                    returnType = task.TypeArguments[0];
                }
                if (returnType.TypeKind is TypeKind.Error or TypeKind.Dynamic || !CanDistributeReturn(expression, returnType, model)) { continue; }
                edits.Add((site.SpanStart, site is ArrowExpressionClauseSyntax ? method.SemicolonToken.Span.End : site.Span.End, () =>
                {
                    output.AppendLine("#line hidden").AppendLine("{");
                    EmitReturn(expression, output, path, probes);
                    output.AppendLine("#line hidden").AppendLine("}");
                }));
            }
            foreach (var local in root.DescendantNodes().OfType<LocalDeclarationStatementSyntax>())
            {
                if (!local.Declaration.Type.IsVar || local.Declaration.Variables.Count != 1 || local.ContainsDirectives
                    || local.Modifiers.Count != 0) { continue; }
                var variable = local.Declaration.Variables[0];
                if (variable.Initializer?.Value is ConditionalExpressionSyntax conditional
                    && model.GetTypeInfo(conditional).Type is INamedTypeSymbol { IsReferenceType: true, IsAnonymousType: false, IsGenericType: false, TypeKind: not TypeKind.Error } resultType
                    && CanDistributeReturn(conditional, resultType, model))
                {
                    var temp = "__raunSelected" + local.SpanStart.ToString(CultureInfo.InvariantCulture);
                    if (root.DescendantTokens().Any(t => t.ValueText == temp)) { continue; }
                    edits.Add((local.SpanStart, local.Span.End, () =>
                    {
                        output.AppendLine("#line hidden");
                        // Infer nullable flow from the two assignments; the original using/await using
                        // declaration still owns the resource for exactly its original lifetime.
                        output.AppendLine("#pragma warning disable CS8632");
                        output.Append(resultType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                            .Append("? ").Append(temp).AppendLine(";");
                        output.AppendLine("#pragma warning restore CS8632");
                        EmitMapped(conditional.Condition, "if (", ")", output, path, probes);
                        output.AppendLine("#line hidden").AppendLine("{");
                        EmitMapped(conditional.WhenTrue, conditional.WhenTrue is ThrowExpressionSyntax ? "" : temp + " = ", ";", output, path, probes);
                        output.AppendLine("#line hidden").AppendLine("} else {");
                        EmitMapped(conditional.WhenFalse, conditional.WhenFalse is ThrowExpressionSyntax ? "" : temp + " = ", ";", output, path, probes);
                        output.AppendLine("#line hidden").AppendLine("}");
                        output.Append(text.ToString(TextSpan.FromBounds(local.SpanStart, conditional.SpanStart))).Append(temp).AppendLine(";");
                    }));
                    continue;
                }
                if (local.UsingKeyword.RawKind != 0) { continue; }
                if (variable.Initializer?.Value is not BinaryExpressionSyntax { Right: ThrowExpressionSyntax fallback } binary
                    || !binary.IsKind(SyntaxKind.CoalesceExpression) || model.GetTypeInfo(binary.Left).Type is not { IsReferenceType: true } type
                    || type.TypeKind is TypeKind.Dynamic or TypeKind.Error
                    || !SymbolEqualityComparer.Default.Equals(type, model.GetTypeInfo(binary).Type)) { continue; }
                var captured = "__raunNonNull" + local.SpanStart.ToString(CultureInfo.InvariantCulture);
                if (root.DescendantTokens().Any(t => t.ValueText == captured)) { continue; }
                edits.Add((local.SpanStart, local.Span.End, () =>
                {
                    EmitMapped(binary.Left, "if ((", ") is not { } " + captured + ")", output, path, probes);
                    output.AppendLine("#line hidden").AppendLine("{");
                    EmitMapped(fallback, "", ";", output, path, probes);
                    output.AppendLine("#line hidden").AppendLine("}");
                    EmitNonNull(binary, "var " + variable.Identifier.Text + " = " + captured + ";", output, path);
                }));
            }
            foreach (var unit in probes.SourceUnits())
            {
                if (edits.Any(e => e.End > e.Start && unit.Span.OverlapsWith(TextSpan.FromBounds(e.Start, e.End)))) { continue; }
                edits.Add((unit.Span.Start, unit.Span.End, () => probes.EmitUnit(output, unit.Span, unit.Mapping)));
            }
            if (edits.Count == 0) { continue; }
            var cursor = 0;
            foreach (var edit in edits.OrderBy(e => e.Start).ThenBy(e => e.End))
            {
                if (edit.Start < cursor) { continue; }
                output.Append(text.ToString(TextSpan.FromBounds(cursor, edit.Start))).AppendLine();
                edit.Emit();
                cursor = edit.End;
                var resume = text.Lines.GetLinePosition(cursor);
                output.AppendLine(CultureInfo.InvariantCulture, $"#line {resume.Line + 1} {path}").Append(' ', resume.Character);
            }
            output.Append(text.ToString(TextSpan.FromBounds(cursor, text.Length)));
            var file = Path.Combine(directory, fileId + ".cs");
            var contents = output.ToString();
            if (!File.Exists(file) || File.ReadAllText(file) != contents) { File.WriteAllText(file, contents); }
            originals.Add(tree.FilePath);
            replacements.Add(file);
            if (nullChecks.Length > 0)
            {
                var guardFile = Path.Combine(directory, fileId + ".nullguards.cs");
                var guards = $"// <auto-generated/>\n#nullable enable\n#pragma checksum {edges} \"{{8829d00f-11b8-4213-878b-770e8597ac16}}\" \"{checksum}\"\n#line hidden\ninternal static class {guardType} {{\n{nullChecks}}}";
                if (!File.Exists(guardFile) || File.ReadAllText(guardFile) != guards) { File.WriteAllText(guardFile, guards); }
                replacements.Add(guardFile);
            }
            if (probes.Helpers(edges, checksum) is { } helpers)
            {
                var helperFile = Path.Combine(directory, fileId + ".edges.cs");
                if (!File.Exists(helperFile) || File.ReadAllText(helperFile) != helpers) { File.WriteAllText(helperFile, helpers); }
                replacements.Add(helperFile);
            }
        }
        File.WriteAllLines(Path.Combine(directory, "originals"), originals);
        File.WriteAllLines(Path.Combine(directory, "replacements"), replacements);
    }

    private static void EmitEdge(StringBuilder output, string document, LinePosition position, int edge)
    {
        int line = position.Line + 1, column = position.Character + edge + 1;
        output.AppendLine(CultureInfo.InvariantCulture, $"#line ({line}, {column}) - ({line}, {column}) 1 {document}");
        output.AppendLine("global::System.GC.KeepAlive(null);");
    }

    private static bool CanDistributeReturn(ExpressionSyntax expression, ITypeSymbol returnType, SemanticModel model)
    {
        if (expression is SwitchExpressionSyntax selection)
        {
            if (selection.Arms.LastOrDefault() is not { Pattern: DiscardPatternSyntax, WhenClause: null }
                || model.GetTypeInfo(selection.GoverningExpression).Type is not { } type
                || type.TypeKind is TypeKind.Dynamic or TypeKind.Error || model.GetConstantValue(selection.GoverningExpression).HasValue) { return false; }
            // A switch statement can apply a legacy implicit conversion that a switch expression would not.
            for (var t = type as INamedTypeSymbol; t is not null; t = t.BaseType)
            {
                if (t.GetMembers("op_Implicit").Length != 0 && t.SpecialType == SpecialType.None) { return false; }
            }
            return selection.Arms.All(a => CanDistributeReturn(a.Expression, returnType, model));
        }
        if (expression is ConditionalExpressionSyntax conditional)
        {
            return !model.GetConstantValue(conditional.Condition).HasValue
                && CanDistributeReturn(conditional.WhenTrue, returnType, model) && CanDistributeReturn(conditional.WhenFalse, returnType, model);
        }
        if (expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.CoalesceExpression))
        {
            return returnType.IsReferenceType && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(binary.Left).Type, returnType)
                && SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(binary).Type, returnType)
                && !model.LookupSymbols(expression.SpanStart, name: "__raunNonNull").Any()
                && !expression.SyntaxTree.GetRoot().DescendantTokens().Any(t => t.ValueText == "__raunNonNull");
        }
        if (expression is ThrowExpressionSyntax) { return true; }
        if (expression.IsKind(SyntaxKind.NullLiteralExpression)) { return returnType.IsReferenceType; }
        return SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(expression).Type, returnType)
            && model.GetConversion(expression).IsIdentity;
    }

    private static void EmitReturn(ExpressionSyntax expression, StringBuilder output, string path, ShortCircuitProbes probes)
    {
        if (expression is ConditionalExpressionSyntax conditional)
        {
            EmitMapped(conditional.Condition, "if (", ")", output, path, probes);
            output.AppendLine("#line hidden").AppendLine("{");
            EmitReturn(conditional.WhenTrue, output, path, probes);
            output.AppendLine("#line hidden").AppendLine("} else {");
            EmitReturn(conditional.WhenFalse, output, path, probes);
            output.AppendLine("#line hidden").AppendLine("}");
        }
        else if (expression is SwitchExpressionSyntax selection)
        {
            EmitMapped(selection.GoverningExpression, "switch (", ")", output, path, probes);
            output.AppendLine("#line hidden").AppendLine("{");
            foreach (var arm in selection.Arms)
            {
                output.AppendLine("#line hidden");
                if (arm.Pattern is DiscardPatternSyntax && arm.WhenClause is null) { output.AppendLine("default:"); }
                else
                {
                    output.Append("case ").Append(arm.Pattern is DiscardPatternSyntax ? "var _" : arm.Pattern.ToString());
                    if (arm.WhenClause is { } guard)
                    {
                        output.AppendLine();
                        EmitMapped(guard.Condition, "when ", ":", output, path, probes);
                    }
                    else { output.AppendLine(":"); }
                }
                EmitReturn(arm.Expression, output, path, probes);
            }
            output.AppendLine("#line hidden").AppendLine("}");
        }
        else if (expression is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.CoalesceExpression))
        {
            EmitMapped(binary.Left, "if ((", ") is { } __raunNonNull)", output, path, probes);
            output.AppendLine("#line hidden").AppendLine("{");
            EmitNonNull(binary, "return __raunNonNull;", output, path);
            output.AppendLine("#line hidden").AppendLine("} else {");
            EmitMapped(binary.Right, binary.Right is ThrowExpressionSyntax ? "" : "return ", ";", output, path, probes);
            output.AppendLine("#line hidden").AppendLine("}");
        }
        else { EmitMapped(expression, expression is ThrowExpressionSyntax ? "" : "return ", ";", output, path, probes); }
    }

    private static void EmitNonNull(BinaryExpressionSyntax binary, string statement, StringBuilder output, string path)
    {
        var op = binary.OperatorToken.GetLocation().GetLineSpan().StartLinePosition;
        output.AppendLine(CultureInfo.InvariantCulture, $"#line ({op.Line + 1}, {op.Character + 1}) - ({op.Line + 1}, {op.Character + 2}) 1 {path}");
        output.AppendLine(statement);
    }

    private static void EmitMapped(ExpressionSyntax expression, string prefix, string suffix, StringBuilder output, string path, ShortCircuitProbes probes)
    {
        var span = expression.GetLocation().GetLineSpan();
        var start = span.StartLinePosition;
        var end = span.EndLinePosition;
        // The enhanced directive maps the synthetic statement to exactly the original arm.
        var rendered = probes.Render(expression.Span);
        var offset = rendered == expression.ToString() ? Math.Max(1, prefix.Length) : prefix.Length + 1;
        output.AppendLine(CultureInfo.InvariantCulture, $"#line ({start.Line + 1}, {start.Character + 1}) - ({end.Line + 1}, {end.Character}) {offset} {path}");
        output.Append(prefix).Append(rendered).AppendLine(suffix);
    }
}
