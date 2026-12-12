using System.Text;
using SharpPortico.Generator.Model;

namespace SharpPortico.Cli.Reporting;

/// <summary>
/// Renders the human summary: the identity, every service with its operations, and the two counts.
/// </summary>
/// <remarks>
/// It is a function of the model and nothing else, which is what lets a test time it against
/// <see cref="JsonReportWriter"/> over one model instead of timing two whole CLI invocations: the mapping that both
/// modes share is the expensive part of a run and it is the same for both, so measuring it twice measured the
/// machine's mood more than the reports. It also means the two documents are written by two siblings rather than one
/// writer and one block of statements inside the command.
/// <para>
/// Line endings are the platform's, exactly as the <see cref="System.IO.TextWriter.WriteLineAsync(string)"/> calls
/// this replaced produced them, so a redirected summary keeps the bytes it had.
/// </para>
/// </remarks>
internal static class TextSummaryWriter
{
    /// <summary>The whole summary as text, ready to be written to standard output.</summary>
    /// <param name="spec">The specification path as it was given on the command line.</param>
    /// <param name="model">The model that was mapped.</param>
    /// <returns>The summary, one line per fact, each ending with the platform's newline.</returns>
    public static string Format(string spec, GrpcModel model)
    {
        var summary = new StringBuilder();

        summary.Append("spec:       ").Append(spec).AppendLine();
        summary.Append("service:    ").Append(model.ServiceName).AppendLine();
        summary.Append("namespace:  ").Append(model.Namespace).AppendLine();
        summary.Append("package:    ").Append(model.ProtoPackage).AppendLine();

        foreach (var service in model.Services)
        {
            summary.Append("rpc:        ").Append(service.Name).Append(" (").Append(service.RpcMethods.Length).Append(')').AppendLine();
            foreach (var rpc in service.RpcMethods)
            {
                summary.Append("  ").Append(rpc.Name).Append(" - ").Append(rpc.HttpMethod).Append(' ').Append(rpc.OriginalPath)
                    .Append(" (").Append(rpc.Kind).Append(')').AppendLine();
            }
        }

        summary.Append("messages:   ").Append(model.Messages.Length).AppendLine();
        summary.Append("enums:      ").Append(model.Enums.Length).AppendLine();

        return summary.ToString();
    }
}
