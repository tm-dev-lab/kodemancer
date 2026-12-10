namespace Kodemancer.PowerShell;

/// <summary>
/// Fail-closed classification of every concrete <c>Ast</c> type of the pinned SDK (M1-18b). The parser understands
/// only the node types marked <see cref="Understood"/>, and even those only in the shapes it handles; every other node
/// becomes an unknown fragment with the reason below. A test reflects over the SDK assembly and fails when a concrete
/// <c>Ast</c> type is missing here, so an SDK upgrade that adds syntax breaks the build until it is classified.
/// Keys are full type names, since three types are not public.
/// </summary>
public static class AstCatalog
{
    /// <summary>Marker for the understood node types.</summary>
    public const string Understood = "";

    private const string Ns = "System.Management.Automation.Language.";

    /// <summary>Type full name → <see cref="Understood"/> or the reason it is an unknown fragment.</summary>
    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Understood grammar: statements of pipeline chains of pipelines of commands with constant arguments and redirects.
        [Ns + "ScriptBlockAst"] = Understood,
        [Ns + "NamedBlockAst"] = Understood,
        [Ns + "PipelineAst"] = Understood,
        [Ns + "PipelineChainAst"] = Understood,
        [Ns + "CommandAst"] = Understood,
        [Ns + "CommandParameterAst"] = Understood,
        [Ns + "StringConstantExpressionAst"] = Understood,
        [Ns + "ConstantExpressionAst"] = Understood,
        [Ns + "FileRedirectionAst"] = Understood,
        [Ns + "MergingRedirectionAst"] = Understood,
        // Understood only as the `$null` redirect target; anywhere else a variable is unknown.
        [Ns + "VariableExpressionAst"] = Understood,

        // Values computed at run time.
        [Ns + "ExpandableStringExpressionAst"] = "a string with variables or subexpressions is expanded at run time",
        [Ns + "SubExpressionAst"] = "a $( ) subexpression runs code",
        [Ns + "ParenExpressionAst"] = "a ( ) expression runs code",
        [Ns + "ArrayExpressionAst"] = "an @( ) expression runs code",
        [Ns + "ArrayLiteralAst"] = "a comma list is a computed value",
        [Ns + "HashtableAst"] = "a hashtable is a computed value",
        [Ns + "ScriptBlockExpressionAst"] = "a script block is code",
        [Ns + "UsingExpressionAst"] = "a $using: variable is read at run time",
        [Ns + "IndexExpressionAst"] = "an index expression is computed at run time",
        [Ns + "MemberExpressionAst"] = "a member access is computed at run time",
        [Ns + "InvokeMemberExpressionAst"] = "a method call runs code",
        [Ns + "BaseCtorInvokeMemberExpressionAst"] = "a constructor call runs code",
        [Ns + "TypeExpressionAst"] = "a .NET type reference can run code",
        [Ns + "ConvertExpressionAst"] = "a type conversion can run code",
        [Ns + "AttributedExpressionAst"] = "an attributed expression is computed at run time",
        [Ns + "BinaryExpressionAst"] = "an operator expression is computed at run time",
        [Ns + "UnaryExpressionAst"] = "an operator expression is computed at run time",
        [Ns + "TernaryExpressionAst"] = "a ternary expression is computed at run time",
        [Ns + "CommandExpressionAst"] = "an expression in a pipeline is computed at run time",
        [Ns + "ErrorExpressionAst"] = "the expression could not be parsed",

        // Statements that are not plain pipelines.
        [Ns + "AssignmentStatementAst"] = "an assignment changes session state",
        [Ns + "IfStatementAst"] = "control flow (if)",
        [Ns + "SwitchStatementAst"] = "control flow (switch)",
        [Ns + "ForStatementAst"] = "control flow (for)",
        [Ns + "ForEachStatementAst"] = "control flow (foreach)",
        [Ns + "WhileStatementAst"] = "control flow (while)",
        [Ns + "DoWhileStatementAst"] = "control flow (do/while)",
        [Ns + "DoUntilStatementAst"] = "control flow (do/until)",
        [Ns + "TryStatementAst"] = "control flow (try)",
        [Ns + "CatchClauseAst"] = "control flow (catch)",
        [Ns + "TrapStatementAst"] = "control flow (trap)",
        [Ns + "BreakStatementAst"] = "control flow (break)",
        [Ns + "ContinueStatementAst"] = "control flow (continue)",
        [Ns + "ReturnStatementAst"] = "control flow (return)",
        [Ns + "ExitStatementAst"] = "control flow (exit)",
        [Ns + "ThrowStatementAst"] = "control flow (throw)",
        [Ns + "BlockStatementAst"] = "a parallel or sequence block runs code",
        [Ns + "StatementBlockAst"] = "a statement block runs code",
        [Ns + "DataStatementAst"] = "a data section runs code",
        [Ns + "ErrorStatementAst"] = "the statement could not be parsed",
        [Ns + "DynamicKeywordStatementAst"] = "a dynamic keyword runs code",
        [Ns + "ConfigurationDefinitionAst"] = "a DSC configuration runs code",
        [Ns + "UsingStatementAst"] = "a using statement loads modules, assemblies or namespaces",

        // Definitions.
        [Ns + "FunctionDefinitionAst"] = "a function definition changes session state",
        [Ns + "ParamBlockAst"] = "a param block",
        [Ns + "ParameterAst"] = "a parameter declaration",
        [Ns + "AttributeAst"] = "an attribute",
        [Ns + "NamedAttributeArgumentAst"] = "an attribute argument",
        [Ns + "TypeConstraintAst"] = "a type constraint",
        [Ns + "TypeDefinitionAst"] = "a class or enum definition",
        [Ns + "PropertyMemberAst"] = "a class member",
        [Ns + "FunctionMemberAst"] = "a class method",
        [Ns + "CompilerGeneratedMemberFunctionAst"] = "a class method",

        // Not produced by the parser (analysis artifacts), unknown if ever seen.
        [Ns + "SequencePointAst"] = "an internal analysis node",
        [Ns + "VariableAnalysis+AssignmentTarget"] = "an internal analysis node",
    };

    /// <summary>The reason a node type is unknown; a type missing from the catalog is unknown too (fail-closed).</summary>
    public static string? UnknownReason(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Types.TryGetValue(type.FullName ?? type.Name, out var reason)
            ? (reason.Length == 0 ? null : reason)
            : $"unclassified syntax ({type.Name})";
    }
}
