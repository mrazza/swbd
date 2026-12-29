using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Switchboard.Analyzers;

/// <summary>
/// Enforces XML documentation comments on internal and <c>private protected</c> types and members
/// when XML documentation generation is enabled for a compilation.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InternalXmlDocAnalyzer : DiagnosticAnalyzer {
  /// <summary>
  /// Diagnostic identifier reported for undocumented internal or <c>private protected</c> symbols.
  /// </summary>
  public const string DiagnosticId = "SWBD0001";

  private const string _category = "Documentation";

  private static readonly DiagnosticDescriptor _rule = new(
      id: DiagnosticId,
      title: "Missing XML comment for internal type or member",
      messageFormat: "Missing XML comment for internal type or member '{0}'",
      category: _category,
      defaultSeverity: DiagnosticSeverity.Warning,
      isEnabledByDefault: true,
      description: "Internal and private protected types and members must have XML " +
                   "documentation comments.");

  /// <summary>
  /// Gets the set of diagnostics supported by this analyzer.
  /// </summary>
  public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
      ImmutableArray.Create(_rule);

  /// <summary>
  /// Registers compilation-start analysis callbacks to validate XML documentation comments on
  /// assembly-internal symbols.
  /// </summary>
  /// <param name="context">The Roslyn analyzer initialization context.</param>
  public override void Initialize(AnalysisContext context) {
    if (context is null) {
      throw new ArgumentNullException(nameof(context));
    }

    context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
    context.EnableConcurrentExecution();
    context.RegisterCompilationStartAction(OnCompilationStart);
  }

  private static void OnCompilationStart(CompilationStartAnalysisContext context) {
    bool hasDocumentationTree = false;
    foreach (SyntaxTree tree in context.Compilation.SyntaxTrees) {
      if (tree.Options.DocumentationMode != DocumentationMode.None) {
        hasDocumentationTree = true;
        break;
      }
    }

    if (!hasDocumentationTree) {
      return;
    }

    context.RegisterSymbolAction(
        AnalyzeSymbol,
        SymbolKind.NamedType,
        SymbolKind.Method,
        SymbolKind.Property,
        SymbolKind.Field,
        SymbolKind.Event);
  }

  private static void AnalyzeSymbol(SymbolAnalysisContext context) {
    ISymbol symbol = context.Symbol;
    if (symbol.IsImplicitlyDeclared) {
      return;
    }

    if (ShouldSkipSpecialSymbol(symbol, context.CancellationToken)) {
      return;
    }

    if (!HasEffectiveInternalAccessibility(symbol)) {
      return;
    }

    if (HasDocumentationOnAnyPart(symbol, context.CancellationToken)) {
      return;
    }

    Location? location = FindFirstNonGeneratedLocation(symbol, context.CancellationToken);
    if (location is null) {
      return;
    }

    string displayName = symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
    context.ReportDiagnostic(Diagnostic.Create(_rule, location, displayName));
  }

  private static bool ShouldSkipSpecialSymbol(
      ISymbol symbol,
      CancellationToken cancellationToken) {
    switch (symbol) {
      case IMethodSymbol method:
        if (method.MethodKind is not (
            MethodKind.Ordinary or
            MethodKind.Constructor or
            MethodKind.UserDefinedOperator or
            MethodKind.Conversion)) {
          return true;
        }

        if (method.PartialImplementationPart is not null) {
          return true;
        }

        if (method.MethodKind == MethodKind.Constructor &&
            IsPrimaryConstructor(method, cancellationToken)) {
          return true;
        }

        return false;

      case IPropertySymbol property:
        if (property.PartialImplementationPart is not null) {
          return true;
        }

        return IsPositionalRecordProperty(property, cancellationToken);

      case IFieldSymbol field:
        return field.AssociatedSymbol is not null;

      default:
        return false;
    }
  }

  private static bool IsPrimaryConstructor(
      IMethodSymbol constructor,
      CancellationToken cancellationToken) {
    if (constructor.DeclaringSyntaxReferences.IsEmpty) {
      return false;
    }

    foreach (SyntaxReference syntaxRef in constructor.DeclaringSyntaxReferences) {
      if (syntaxRef.GetSyntax(cancellationToken) is not TypeDeclarationSyntax) {
        return false;
      }
    }

    return true;
  }

  private static bool IsPositionalRecordProperty(
      IPropertySymbol property,
      CancellationToken cancellationToken) {
    if (property.DeclaringSyntaxReferences.IsEmpty) {
      return false;
    }

    foreach (SyntaxReference syntaxRef in property.DeclaringSyntaxReferences) {
      if (syntaxRef.GetSyntax(cancellationToken) is not ParameterSyntax) {
        return false;
      }
    }

    return true;
  }

  private static bool HasEffectiveInternalAccessibility(ISymbol symbol) {
    if (symbol is INamedTypeSymbol { IsFileLocal: true }) {
      return false;
    }

    Accessibility declared = symbol.DeclaredAccessibility;
    if (!IsDocumentableAccessibility(declared)) {
      return false;
    }

    bool isExternallyVisible = IsExternallyVisibleAccessibility(declared);

    for (INamedTypeSymbol? container = symbol.ContainingType;
         container is not null;
         container = container.ContainingType) {
      if (container.IsFileLocal) {
        return false;
      }

      Accessibility containerAccessibility = container.DeclaredAccessibility;
      if (!IsDocumentableAccessibility(containerAccessibility)) {
        return false;
      }

      if (!IsExternallyVisibleAccessibility(containerAccessibility)) {
        isExternallyVisible = false;
      }
    }

    return !isExternallyVisible;
  }

  private static bool IsDocumentableAccessibility(Accessibility accessibility) =>
      accessibility is
          Accessibility.Public or
          Accessibility.Protected or
          Accessibility.ProtectedOrInternal or
          Accessibility.Internal or
          Accessibility.ProtectedAndInternal;

  private static bool IsExternallyVisibleAccessibility(Accessibility accessibility) =>
      accessibility is
          Accessibility.Public or
          Accessibility.Protected or
          Accessibility.ProtectedOrInternal;

  private static bool HasDocumentationOnAnyPart(
      ISymbol symbol,
      CancellationToken cancellationToken) {
    if (HasDocumentationOnReferences(symbol.DeclaringSyntaxReferences, cancellationToken)) {
      return true;
    }

    if (symbol is IMethodSymbol { PartialDefinitionPart: IMethodSymbol defMethod } &&
        HasDocumentationOnReferences(defMethod.DeclaringSyntaxReferences, cancellationToken)) {
      return true;
    }

    if (symbol is IMethodSymbol { PartialImplementationPart: IMethodSymbol implMethod } &&
        HasDocumentationOnReferences(implMethod.DeclaringSyntaxReferences, cancellationToken)) {
      return true;
    }

    if (symbol is IPropertySymbol { PartialDefinitionPart: IPropertySymbol defProp } &&
        HasDocumentationOnReferences(defProp.DeclaringSyntaxReferences, cancellationToken)) {
      return true;
    }

    if (symbol is IPropertySymbol { PartialImplementationPart: IPropertySymbol implProp } &&
        HasDocumentationOnReferences(implProp.DeclaringSyntaxReferences, cancellationToken)) {
      return true;
    }

    return false;
  }

  private static bool HasDocumentationOnReferences(
      ImmutableArray<SyntaxReference> references,
      CancellationToken cancellationToken) {
    foreach (SyntaxReference syntaxRef in references) {
      SyntaxTree tree = syntaxRef.SyntaxTree;
      if (tree.Options.DocumentationMode == DocumentationMode.None) {
        continue;
      }

      if (IsGeneratedCode(tree, cancellationToken)) {
        continue;
      }

      SyntaxNode node = syntaxRef.GetSyntax(cancellationToken);
      if (HasXmlDocComment(node)) {
        return true;
      }
    }

    return false;
  }

  private static bool HasXmlDocComment(SyntaxNode node) {
    SyntaxNode target = GetDocumentationTargetNode(node);
    foreach (SyntaxTrivia trivia in target.GetLeadingTrivia()) {
      if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
          trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)) {
        return true;
      }
    }

    return false;
  }

  private static SyntaxNode GetDocumentationTargetNode(SyntaxNode node) {
    if (node is VariableDeclaratorSyntax &&
        node.Parent?.Parent is BaseFieldDeclarationSyntax fieldDeclaration) {
      return fieldDeclaration;
    }

    return node;
  }

  private static Location? FindFirstNonGeneratedLocation(
      ISymbol symbol,
      CancellationToken cancellationToken) {
    if (symbol is IMethodSymbol { PartialDefinitionPart: IMethodSymbol defMethod }) {
      Location? defLocation = FindFirstNonGeneratedLocation(
          defMethod.DeclaringSyntaxReferences,
          cancellationToken);
      if (defLocation is not null) {
        return defLocation;
      }
    }

    if (symbol is IPropertySymbol { PartialDefinitionPart: IPropertySymbol defProp }) {
      Location? defLocation = FindFirstNonGeneratedLocation(
          defProp.DeclaringSyntaxReferences,
          cancellationToken);
      if (defLocation is not null) {
        return defLocation;
      }
    }

    return FindFirstNonGeneratedLocation(symbol.DeclaringSyntaxReferences, cancellationToken);
  }

  private static Location? FindFirstNonGeneratedLocation(
      ImmutableArray<SyntaxReference> references,
      CancellationToken cancellationToken) {
    foreach (SyntaxReference syntaxRef in references) {
      SyntaxTree tree = syntaxRef.SyntaxTree;
      if (tree.Options.DocumentationMode == DocumentationMode.None) {
        continue;
      }

      if (IsGeneratedCode(tree, cancellationToken)) {
        continue;
      }

      SyntaxNode node = syntaxRef.GetSyntax(cancellationToken);
      return GetDeclarationLocation(node);
    }

    return null;
  }

  private static Location GetDeclarationLocation(SyntaxNode node) =>
      node switch {
        BaseTypeDeclarationSyntax typeDecl => typeDecl.Identifier.GetLocation(),
        DelegateDeclarationSyntax delegateDecl => delegateDecl.Identifier.GetLocation(),
        MethodDeclarationSyntax methodDecl => methodDecl.Identifier.GetLocation(),
        ConstructorDeclarationSyntax ctorDecl => ctorDecl.Identifier.GetLocation(),
        OperatorDeclarationSyntax opDecl => opDecl.OperatorToken.GetLocation(),
        ConversionOperatorDeclarationSyntax convDecl => convDecl.Type.GetLocation(),
        PropertyDeclarationSyntax propDecl => propDecl.Identifier.GetLocation(),
        IndexerDeclarationSyntax indexerDecl => indexerDecl.ThisKeyword.GetLocation(),
        EventDeclarationSyntax eventDecl => eventDecl.Identifier.GetLocation(),
        VariableDeclaratorSyntax varDecl => varDecl.Identifier.GetLocation(),
        EnumMemberDeclarationSyntax enumMemberDecl => enumMemberDecl.Identifier.GetLocation(),
        _ => node.GetLocation(),
      };

  private static bool IsGeneratedCode(SyntaxTree tree, CancellationToken cancellationToken) {
    string filePath = tree.FilePath;
    if (!string.IsNullOrEmpty(filePath) &&
        (filePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) ||
         filePath.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))) {
      return true;
    }

    SyntaxNode root = tree.GetRoot(cancellationToken);
    foreach (SyntaxTrivia trivia in root.GetLeadingTrivia()) {
      if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
          trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)) {
        string text = trivia.ToString();
        if (text.IndexOf("<auto-generated", StringComparison.OrdinalIgnoreCase) >= 0) {
          return true;
        }
      }
    }

    return false;
  }
}
