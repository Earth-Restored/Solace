using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Solace.Analyzer.Tests;

public sealed class ImmediateHandlerCancellationTokenSuppressorTests
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class FakeIde0060Analyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Rule = new(
            "IDE0060",
            "Unused parameter",
            "Remove unused parameter '{0}'",
            "Style",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSymbolAction(ctx =>
            {
                if (ctx.Symbol is IParameterSymbol param)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(Rule, param.Locations[0], param.Name));
                }
            }, SymbolKind.Parameter);
        }
    }

    private static async Task<ImmutableArray<Diagnostic>> RunWithSuppressorAsync(string source)
    {
        const string attributeStub = """
            namespace Immediate.Handlers.Shared
            {
                [System.AttributeUsage(System.AttributeTargets.Class)]
                public sealed class HandlerAttribute : System.Attribute { }
            }
            """;

        var trees = new[]
        {
            CSharpSyntaxTree.ParseText(attributeStub),
            CSharpSyntaxTree.ParseText(source),
        };

        var references = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(CancellationToken).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
        };

        var compilation = CSharpCompilation.Create(
            "TestAssembly",
            trees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(
            [new FakeIde0060Analyzer(), new ImmediateHandlerCancellationTokenSuppressor()],
            new CompilationWithAnalyzersOptions(
                options: new AnalyzerOptions([]),
                onAnalyzerException: null,
                concurrentAnalysis: false,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: true));

        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Test]
    public async Task Suppresses_Ide0060_OnHandlerHandleAsyncCancellationToken()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Immediate.Handlers.Shared;

            [Handler]
            public sealed class MyHandler
            {
                public ValueTask HandleAsync(int request, CancellationToken ct) => ValueTask.CompletedTask;
            }
            """;

        var diagnostics = await RunWithSuppressorAsync(source);
        var ctDiag = diagnostics.Single(d => d.Id == "IDE0060" && d.GetMessage().Contains("'ct'", StringComparison.Ordinal));
        var reqDiag = diagnostics.Single(d => d.Id == "IDE0060" && d.GetMessage().Contains("'request'", StringComparison.Ordinal));

        await Assert.That(ctDiag.IsSuppressed).IsTrue();
        await Assert.That(reqDiag.IsSuppressed).IsFalse();
    }

    [Test]
    public async Task DoesNotSuppress_WhenMissingHandlerAttribute_Or_WrongMethodName()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            using Immediate.Handlers.Shared;

            public sealed class NonHandler
            {
                public ValueTask HandleAsync(CancellationToken ct1) => ValueTask.CompletedTask;
            }

            [Handler]
            public sealed class WrongMethodHandler
            {
                public ValueTask OtherMethodAsync(CancellationToken ct2) => ValueTask.CompletedTask;
            }
            """;

        var diagnostics = await RunWithSuppressorAsync(source);
        var ct1Diag = diagnostics.Single(d => d.Id == "IDE0060" && d.GetMessage().Contains("'ct1'", StringComparison.Ordinal));
        var ct2Diag = diagnostics.Single(d => d.Id == "IDE0060" && d.GetMessage().Contains("'ct2'", StringComparison.Ordinal));

        await Assert.That(ct1Diag.IsSuppressed).IsFalse();
        await Assert.That(ct2Diag.IsSuppressed).IsFalse();
    }
}
