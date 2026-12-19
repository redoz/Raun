using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Raun.Generator.Lowering;

/// <summary>The original-source span of a step's DSL call, for span-form #line emission. 0-based
/// (Roslyn LinePosition); the emitter converts to the directive's 1-based form.</summary>
internal readonly record struct SourceSpan(
    string File, int StartLine, int StartChar, int EndLine, int EndChar);

/// <summary>
/// One thing a step declares about a resource: a role, from a <c>[Created]/[Read]/[Updated]/[Deleted]</c>
/// attribute (or a custom action deriving from one) on a parameter or the return value, or a link between
/// the resource of an action and one of its named inputs. For a role, <see cref="Effect"/> is the runtime
/// <c>ResourceContext</c> method name (Read/Create/Update/Delete); for a link it is <c>Link</c>.
/// <see cref="Expression"/> is the resource: the lowered argument for a parameter, the link's target, or
/// <c>__r</c> for the return value.
/// </summary>
internal readonly record struct ResourceRoleClaim
{
    private readonly Syn<ExpressionSyntax> _expression;
    private readonly EquatableArray<Syn<ExpressionSyntax>> _subjectExpressions;

    public ResourceRoleClaim(string Effect, ExpressionSyntax Expression, bool IsReturn)
    {
        this.Effect = Effect;
        _expression = Expression;
        this.IsReturn = IsReturn;
    }

    public string Effect { get; init; }
    public ResourceRoleMetadata? Action { get; init; }
    public string? RelationshipAttributeIdentity { get; init; }
    public string? RelationshipPropertyName { get; init; }

    public ExpressionSyntax Expression
    {
        get => _expression.Node!;
        init => _expression = value;
    }

    public bool IsReturn { get; init; }

    /// <summary>For a link, the resource it starts at (a parameter's lowered argument, or <c>__r</c>), so
    /// the runtime records source→target. Empty for a role.</summary>
    public IReadOnlyList<ExpressionSyntax> SubjectExpressions
    {
        get => new SynList<ExpressionSyntax>(_subjectExpressions);
        init => _subjectExpressions = SynList<ExpressionSyntax>.Wrap(value);
    }
}

/// <summary>A lowered branch guard: the node runs only when node <see cref="ConditionIndex"/> passed
/// and selected <see cref="Arm"/>. Mirrors <c>Raun.Model.Guard</c>.</summary>
internal readonly record struct ParsedGuard(int ConditionIndex, int Arm);

/// <summary>How a branch's condition node is written.</summary>
internal enum BranchForm
{
    /// <summary><c>if (await S)</c>: arm 0 when the value is true, arm 1 otherwise.</summary>
    Truth,

    /// <summary><c>if (await S is P)</c>: arm 0 when the value matches <see cref="ParsedBranch.Pattern"/>.</summary>
    Pattern,

    /// <summary><c>switch (await S)</c>: arm k is section k.</summary>
    Switch,
}

/// <summary>
/// A condition node's branch, lowered: what the emitter turns into <c>ScenarioNode.SelectArm</c> and
/// <c>Arms</c>. Patterns and labels are already re-hosted (names qualified, step outputs read through
/// <c>__inputs</c>).
/// </summary>
internal sealed record ParsedBranch
{
    private readonly Syn<TypeSyntax> _valueType;
    private readonly Syn<PatternSyntax> _pattern;
    private readonly EquatableArray<Syn<SwitchSectionSyntax>> _sections;
    private readonly EquatableArray<string> _armLabels;

    public BranchForm Form { get; init; }

    /// <summary>The condition step's result type: what <c>__inputs.Get&lt;T&gt;</c> reads.</summary>
    public TypeSyntax ValueType { get => _valueType.Node!; init => _valueType = value; }

    public PatternSyntax? Pattern { get => _pattern.Node; init => _pattern = value; }

    /// <summary>For <see cref="BranchForm.Switch"/>: one section per arm, labels only (no statements).</summary>
    public IReadOnlyList<SwitchSectionSyntax> Sections
    {
        get => new SynList<SwitchSectionSyntax>(_sections);
        init => _sections = SynList<SwitchSectionSyntax>.Wrap(value);
    }

    public IReadOnlyList<string> ArmLabels
    {
        get => _armLabels;
        init => _armLabels = Equatable.Of(value);
    }
}

/// <summary>One reduced contended-resource use of a scenario: the token type (fully qualified, for
/// <c>typeof</c>) and the mode name (<c>Shared</c> or <c>Exclusive</c>) as spelled on
/// <c>Raun.LockMode</c>. <see cref="SortKey"/> is the type's fully-qualified display string — an
/// ordering key so emission is deterministic, never emitted itself.</summary>
internal readonly record struct ParsedUse
{
    private readonly Syn<TypeSyntax> _resource;

    public ParsedUse(TypeSyntax Resource, string Mode, string SortKey)
    {
        _resource = Resource;
        this.Mode = Mode;
        this.SortKey = SortKey;
    }

    public TypeSyntax Resource
    {
        get => _resource.Node!;
        init => _resource = value;
    }

    public string Mode { get; init; }

    public string SortKey { get; init; }
}

/// <summary>
/// A diagnostic the parser found in a scenario: the descriptor id, its message arguments, and where.
/// Carried as plain values — never a <c>Location</c>, which would pin a syntax tree in the incremental
/// pipeline — and rebuilt into an external-file location when the generator reports it.
/// </summary>
internal readonly record struct ScenarioDiagnostic(
    string Id, EquatableArray<string> Arguments, string File, int SpanStart, int SpanLength, SourceSpan Lines);

/// <summary>The parser's verdict on one scenario: the lowered scenario, or the diagnostics that kept
/// it from lowering — never both, never neither, which is why the only ways to make one are
/// <see cref="Lowered"/> and <see cref="Refused"/>.</summary>
internal sealed record ParseOutcome
{
    private ParseOutcome(ParsedScenario? scenario, EquatableArray<ScenarioDiagnostic> diagnostics)
    {
        Scenario = scenario;
        Diagnostics = diagnostics;
    }

    public ParsedScenario? Scenario { get; }

    public EquatableArray<ScenarioDiagnostic> Diagnostics { get; }

    public static ParseOutcome Lowered(ParsedScenario scenario)
    {
        if (scenario is null)
        {
            throw new System.ArgumentNullException(nameof(scenario));
        }
        return new(scenario, EquatableArray<ScenarioDiagnostic>.Empty);
    }

    public static ParseOutcome Refused(EquatableArray<ScenarioDiagnostic> diagnostics)
        => diagnostics.Count > 0
            ? new(null, diagnostics)
            : throw new System.ArgumentException("a refused scenario carries at least one diagnostic", nameof(diagnostics));
}

/// <summary>
/// What the registry file needs to know about one scenario: the name of its generated builder
/// method, the id that tells it from another scenario with the same name, and the method full name it
/// registers under. Deliberately nothing else — the registry must not move when a step body is edited.
/// </summary>
internal readonly record struct RegistryEntry(string SafeName, string ScenarioId, string MethodFullName, string? RegistrationKey = null);

/// <summary>
/// The names more than one scenario would get. Letters and digits are all a generated name keeps, so
/// <c>Foo_Bar.Baz</c> and <c>Foo.Bar_Baz</c> come out the same, and Roslyn compares hint names without
/// case, so <c>Login</c> and <c>LogIn</c> do too. A second file with a taken name throws and takes
/// every generated file with it. The scenarios of a shared name add their ids to it; every other
/// scenario keeps the plain one.
/// </summary>
internal readonly record struct SharedNames(EquatableArray<string> Names)
{
    public static SharedNames Of(IEnumerable<RegistryEntry> scenarios)
        => new(scenarios
            .GroupBy(scenario => scenario.SafeName, StringComparer.OrdinalIgnoreCase)
            .Where(sharing => sharing.Count() > 1)
            .Select(sharing => sharing.Key.ToUpperInvariant())
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray());

    /// <summary>The name of one scenario's file and builder method.</summary>
    public string NameOf(string safeName, string scenarioId)
        => Names.Contains(safeName.ToUpperInvariant()) ? safeName + "_" + scenarioId : safeName;
}

/// <summary>A lowered scenario ready for emission.</summary>
internal sealed record ParsedScenario
{
    public string MethodFullName { get; init; } = "";
    public string? RegistrationKey { get; init; }
    public string Namespace { get; init; } = "";       // declaring namespace, "" for global
    public string TypeName { get; init; } = "";        // declaring type, nested joined with '+'
    public string SafeName { get; init; } = "";        // identifier-safe form for generated members
    public string ScenarioId { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? ClassDisplayName { get; init; }
    public string? SourceFile { get; init; }
    public int SourceLine { get; init; }
    public string? TypeSourceFile { get; init; }
    public int TypeSourceLine { get; init; }
    public int TimeoutMs { get; init; }
    private readonly EquatableArray<Syn<UsingDirectiveSyntax>> _usings;
    private readonly EquatableArray<ParsedStep> _steps;
    private readonly EquatableArray<ParsedUse> _uses;
    private readonly EquatableArray<ParsedTag> _tags;

    public IReadOnlyList<UsingDirectiveSyntax> Usings
    {
        get => new SynList<UsingDirectiveSyntax>(_usings);
        init => _usings = SynList<UsingDirectiveSyntax>.Wrap(value);
    }

    public IReadOnlyList<ParsedStep> Steps
    {
        get => _steps;
        init => _steps = Equatable.Of(value);
    }

    /// <summary>The scenario teardown policy as the underlying <c>Raun.Run</c> value.</summary>
    public int TeardownPolicy { get; init; }

    private readonly Syn<TypeSyntax> _declaringType;

    /// <summary>For a scenario with a world, its declaring class (fully qualified), so the definition
    /// can carry the method a world reads its settings from. Null otherwise, which leaves the emitted
    /// definition exactly as it was.</summary>
    public TypeSyntax? DeclaringType
    {
        get => _declaringType.Node;
        init => _declaringType = value;
    }

    /// <summary>The <c>[Scenario]</c> method's simple name.</summary>
    public string MethodName { get; init; } = "";

    private readonly EquatableArray<Syn<TypeSyntax>> _methodParameterTypes;

    /// <summary>The <c>[Scenario]</c> method's parameter types in order, as <c>typeof</c> can spell
    /// them. With the name they pick out the one method, whatever else the class calls the same.</summary>
    public IReadOnlyList<TypeSyntax> MethodParameterTypes
    {
        get => new SynList<TypeSyntax>(_methodParameterTypes);
        init => _methodParameterTypes = SynList<TypeSyntax>.Wrap(value);
    }

    /// <summary>Every [Uses&lt;T&gt;] the scenario is subject to, one per type (Exclusive wins),
    /// sorted by <see cref="ParsedUse.SortKey"/> so emission is deterministic. Empty ⇒ no initializer.</summary>
    public IReadOnlyList<ParsedUse> Uses
    {
        get => _uses;
        init => _uses = Equatable.Of(value);
    }

    /// <summary>Every [Tag] the scenario is subject to, assembly first and the scenario method last,
    /// each pair once. Empty ⇒ no initializer.</summary>
    public IReadOnlyList<ParsedTag> Tags
    {
        get => _tags;
        init => _tags = Equatable.Of(value);
    }
}

/// <summary>One <c>key=value</c> scenario tag, as written on its <c>[Tag]</c>.</summary>
internal readonly record struct ParsedTag(string Key, string Value);

/// <summary>One lowered step (graph node).</summary>
internal sealed record ParsedStep
{
    public int Index { get; init; }
    public string StepId { get; init; } = "";
    public string Phase { get; init; } = "";           // Given/When/Then
    public string OperationName { get; init; } = "";
    public string? SourceFile { get; init; }
    public int SourceLine { get; init; }

    /// <summary>Original span of the DSL invocation, for column-accurate #line mapping; null when
    /// the input was parsed without a path (e.g. pathless snapshot harness) ⇒ no directive.</summary>
    public SourceSpan? CallSpan { get; init; }

    public int TimeoutMs { get; init; }
    private readonly EquatableArray<int> _dependsOn;
    private readonly EquatableArray<ParsedGuard> _guards;
    private readonly EquatableArray<int> _mergeSources;
    private readonly EquatableArray<int> _waitsFor;
    private readonly EquatableArray<ResourceRoleClaim> _resourceClaims;
    private readonly Syn<TypeSyntax> _resultType = new(PredefinedType(Token(SyntaxKind.ObjectKeyword)));
    private readonly Syn<InvocationExpressionSyntax> _invokeCall;
    private readonly Syn<ExpressionSyntax> _prepareArguments;
    private readonly Syn<ExpressionSyntax> _arrayValue;
    private readonly Syn<ExpressionSyntax> _inlineTitle;
    private readonly EquatableArray<Syn<StatementSyntax>> _inlineArguments;
    private readonly Syn<ExpressionSyntax> _titleExpression;
    private readonly Syn<ExpressionSyntax> _completedTitleExpression;
    private readonly EquatableArray<Syn<ExpressionSyntax>> _notes;

    public IReadOnlyList<ExpressionSyntax> NoteExpressions
    {
        get => new SynList<ExpressionSyntax>(_notes);
        init => _notes = SynList<ExpressionSyntax>.Wrap(value);
    }

    public IReadOnlyList<int> DependsOn
    {
        get => _dependsOn;
        init => _dependsOn = Equatable.Of(value);
    }
    public string? GroupId { get; init; }

    /// <summary>True when the DSL method returns a value (Task&lt;T&gt;/ValueTask&lt;T&gt;).</summary>
    public bool HasResult { get; init; }

    /// <summary>Fully-qualified output type (the T), or <c>object</c> when there is no result.</summary>
    public TypeSyntax ResultType
    {
        get => _resultType.Node!;
        init => _resultType = value;
    }

    /// <summary>The rewritten DSL invocation, e.g. <c>Given.PatientExists("Jane")</c>. Null for a
    /// synthetic (merge/pass-through) or teardown node, which never invokes anything.</summary>
    public InvocationExpressionSyntax? InvokeCall
    {
        get => _invokeCall.Node;
        init => _invokeCall = value;
    }

    /// <summary>Captures bound argument values once, in authored order, when this step launches.</summary>
    public ExpressionSyntax? PrepareArgumentsExpression
    {
        get => _prepareArguments.Node;
        init => _prepareArguments = value;
    }

    /// <summary>Stack-bound arguments captured inside Invoke, before its first await.</summary>
    public IReadOnlyList<StatementSyntax> InlineArgumentStatements
    {
        get => new SynList<StatementSyntax>(_inlineArguments);
        init => _inlineArguments = SynList<StatementSyntax>.Wrap(value);
    }

    public ExpressionSyntax? InlineTitleExpression
    {
        get => _inlineTitle.Node;
        init => _inlineTitle = value;
    }

    /// <summary>Display name with constant placeholders already substituted.</summary>
    public string DisplayNameTemplate { get; init; } = "";

    /// <summary>A title builder using __inputs and explicit __formatting services; null when the
    /// display name is fully constant.</summary>
    public ExpressionSyntax? TitleExpression
    {
        get => _titleExpression.Node;
        init => _titleExpression = value;
    }

    /// <summary>Completes return holes using only the frozen title and the actual output.</summary>
    public ExpressionSyntax? CompletedTitleExpression
    {
        get => _completedTitleExpression.Node;
        init => _completedTitleExpression = value;
    }

    /// <summary>
    /// Resource roles lowered from the step's role attributes, in declaration order (parameter roles
    /// first, then a return role). Empty when the step declares no roles ⇒ the emitter inserts nothing.
    /// </summary>
    public IReadOnlyList<ResourceRoleClaim> ResourceClaims
    {
        get => _resourceClaims;
        init => _resourceClaims = Equatable.Of(value);
    }

    /// <summary>Branch guards gating this step; all must hold. Empty for an unconditional step.</summary>
    public IReadOnlyList<ParsedGuard> Guards
    {
        get => _guards;
        init => _guards = Equatable.Of(value);
    }

    /// <summary>Mutually exclusive candidate producers for a merge (phi) node, or the single source of
    /// a pass-through alias. Empty for an ordinary step.</summary>
    public IReadOnlyList<int> MergeSources
    {
        get => _mergeSources;
        init => _mergeSources = Equatable.Of(value);
    }

    /// <summary>Ordering-only predecessors (see <c>Raun.Model.ScenarioNode.WaitsFor</c>): the last
    /// steps of every arm of the <c>if</c> this statement follows. Empty for most steps.</summary>
    public IReadOnlyList<int> WaitsFor
    {
        get => _waitsFor;
        init => _waitsFor = Equatable.Of(value);
    }

    /// <summary>True for generator plumbing (merge/pass-through, case, array) rather than a business step.</summary>
    public bool IsSynthetic { get; init; }

    /// <summary>True for the scenario's single teardown node — discovered and numbered like an
    /// ordinary step, but run by the scheduler after the DAG rather than as part of it.</summary>
    public bool IsTeardown { get; init; }

    /// <summary>True for the Setup node of a scenario with a world (see <c>Raun.Model.ScenarioNode.IsSetup</c>).</summary>
    public bool IsSetup { get; init; }

    /// <summary>When this step is a branch's condition: how it selects an arm. Null otherwise.</summary>
    public ParsedBranch? Branch { get; init; }

    /// <summary>For a case node: re-runs one arm's pattern on the condition's recorded value and
    /// returns the pattern's variables. Null for every other node.</summary>
    public ParsedCaseBinding? CaseBinding { get; init; }

    /// <summary>For an array node: the array of an array group's results, <c>new T[] {
    /// __inputs.Get&lt;T&gt;(1), … }</c>, which the node builds once. Null for every other node.</summary>
    public ExpressionSyntax? ArrayValue
    {
        get => _arrayValue.Node;
        init => _arrayValue = value;
    }
}

/// <summary>
/// A case node's body, lowered: the arm's pattern re-matched on the condition's recorded value
/// (<c>__v</c>), and the variables it declares.
/// </summary>
internal sealed record ParsedCaseBinding
{
    private readonly Syn<TypeSyntax> _valueType;
    private readonly Syn<ExpressionSyntax> _match;
    private readonly Syn<ExpressionSyntax> _result;

    public int ConditionIndex { get; init; }

    /// <summary>The condition step's result type.</summary>
    public TypeSyntax ValueType { get => _valueType.Node!; init => _valueType = value; }

    /// <summary>A bool expression over <c>__v</c> that matches the arm and declares its variables,
    /// e.g. <c>__v is Rejected rejected</c> or <c>!(__v is not Rejected rejected)</c>.</summary>
    public ExpressionSyntax Match { get => _match.Node!; init => _match = value; }

    /// <summary>The variables: <c>rejected</c>, or <c>(big, total)</c>.</summary>
    public ExpressionSyntax Result { get => _result.Node!; init => _result = value; }
}
