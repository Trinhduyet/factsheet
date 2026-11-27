using Microsoft.Extensions.Options;
using Scriban;
using Scriban.Runtime;
using Scriban.Syntax;

namespace Factsheet.Web.Factsheets;

public sealed class ScribanRenderer(IOptions<FactsheetRuntimeOptions> options)
{
    private readonly FactsheetRuntimeOptions _options = options.Value;

    public async Task<string> RenderAsync(string source, ScriptObject globals, CancellationToken cancellationToken)
    {
        var template = Template.Parse(source, "template.scriban");
        if (template.HasErrors)
        {
            throw new DesignValidationException(template.Messages.Select(message => message.ToString()).ToArray());
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.RenderTimeoutSeconds, 1, 10)));
        var context = new TemplateContext(new ScriptObject())
        {
            LoopLimit = 2_000,
            RecursiveLimit = 32,
            LimitToString = _options.MaximumOutputCharacters,
            OutputLimit = _options.MaximumOutputCharacters,
            OnOutputLimit = ScriptLimitBehavior.Throw,
            OnStringLimit = ScriptLimitBehavior.Throw,
            CancellationToken = timeout.Token,
            TemplateLoader = null
        };
        context.PushGlobal(globals);

        try
        {
            return await Task.Run(() => template.Render(context), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FactsheetRenderTimeoutException();
        }
        catch (ScriptAbortException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new FactsheetRenderTimeoutException(exception);
        }
    }
}

public sealed class FactsheetRenderTimeoutException(Exception? innerException = null)
    : Exception("Factsheet template rendering exceeded its time limit.", innerException);
