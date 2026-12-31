using System.Net.Http.Headers;
using System.Net.Mail;
using System.Text.Encodings.Web;

namespace Blabbo.Web.Services;

public enum EmailSubmission { Accepted, Retry, Failed, Unknown }

public interface IAccountEmail
{
    bool Available { get; }
    Task<bool> SendAsync(string to, string subject, string message, string? path, string? action, CancellationToken ct);
    async Task<EmailSubmission> SubmitAsync(string to, string subject, string message, string? path, string? action, CancellationToken ct)
        => await SendAsync(to,subject,message,path,action,ct) ? EmailSubmission.Accepted : EmailSubmission.Retry;
}

public sealed class SendGridAccountEmail(
    HttpClient client, IConfiguration config, ILogger<SendGridAccountEmail> logger) : IAccountEmail
{
    private Uri? PublicUrl => Uri.TryCreate(config.BlabboValue("BLABBO_PUBLIC_BASE_URL"), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        ? uri : null;

    public bool Available => PublicUrl != null
        && !string.IsNullOrWhiteSpace(config.BlabboValue("BLABBO_SENDGRID_API_KEY"))
        && MailAddress.TryCreate(config.BlabboValue("BLABBO_SENDGRID_FROM_EMAIL"), out _)
        && !string.IsNullOrWhiteSpace(config.BlabboValue("BLABBO_SENDGRID_FROM_NAME"));

    public async Task<bool> SendAsync(string to, string subject, string message, string? path, string? action, CancellationToken ct)
        => await SubmitAsync(to,subject,message,path,action,ct) == EmailSubmission.Accepted;

    public async Task<EmailSubmission> SubmitAsync(string to, string subject, string message, string? path, string? action, CancellationToken ct)
    {
        if (!Available) return EmailSubmission.Failed;
        var url = path == null ? null : new Uri(PublicUrl!, path).AbsoluteUri;
        var encode = HtmlEncoder.Default;
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.BlabboValue("BLABBO_SENDGRID_API_KEY"));
        request.Content = JsonContent.Create(new
        {
            personalizations = new[] { new { to = new[] { new { email = to } } } },
            from = new { email = config.BlabboValue("BLABBO_SENDGRID_FROM_EMAIL"), name = config.BlabboValue("BLABBO_SENDGRID_FROM_NAME") },
            subject,
            content = new[]
            {
                new { type = "text/plain", value = url == null ? message : $"{message}\n\n{action}\n{url}" },
                new
                {
                    type = "text/html",
                    value = $"<h1>Blabbo</h1><p>{encode.Encode(message)}</p>" +
                        (url == null ? "" : $"<p><a href=\"{encode.Encode(url)}\">{encode.Encode(action!)}</a></p>")
                }
            },
            tracking_settings = new
            {
                click_tracking = new { enable = false, enable_text = false },
                open_tracking = new { enable = false }
            }
        });

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return EmailSubmission.Accepted;
            logger.LogWarning("SendGrid rejected an account email with HTTP {StatusCode}.", (int)response.StatusCode);
            return (int)response.StatusCode is 429 or >= 500 ? EmailSubmission.Retry : EmailSubmission.Failed;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("SendGrid transport failed with {Error}.", ex.HttpRequestError);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("SendGrid account email timed out.");
        }
        return EmailSubmission.Unknown;
    }
}
