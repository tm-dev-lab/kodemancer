using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// The pacer's token estimate of a request before it is sent (PRV-020): the text length of message
/// content, tool names and arguments, tool results, provider items and tool schemas, plus 16
/// characters per message, divided by 4; plus 1500 tokens per image. Image bytes are never encoded.
/// </summary>
public static class PaceCostEstimator
{
    public static long Estimate(ModelRequest request, TransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        long chars = 0;
        long images = 0;
        foreach (var message in request.Messages)
        {
            chars += options.EstimateCharsPerMessage;
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case TextPart text:
                        chars += text.Text.Length;
                        break;
                    case ToolCallPart call:
                        chars += call.Name.Length + call.ArgumentsJson.Length;
                        break;
                    case ToolResultPart result:
                        chars += result.Content.Length;
                        break;
                    case OpaqueProviderItem item:
                        chars += item.RawJson.Length;
                        break;
                    case ImagePart:
                        images++;
                        break;
                    default:
                        break;
                }
            }
        }
        foreach (var tool in request.Tools)
        {
            chars += tool.Name.Length + tool.Description.Length + tool.ParametersSchema.GetRawText().Length;
        }
        return (chars / Math.Max(1, options.EstimateCharsPerToken)) + (images * options.EstimateTokensPerImage);
    }
}
