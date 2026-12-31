using System.Net;
using System.Text.Json;
using Blabbo.Web.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Blabbo.Tests.Unit;

[TestClass]
public class AccountEmailTests
{
    [TestMethod]
    public async Task SendGrid_UsesTrustedUrlAndDisablesTracking()
    {
        using var handler = new CaptureRequest();
        using var client = new HttpClient(handler);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BLABBO_SENDGRID_API_KEY"] = "test-mail-key",
            ["BLABBO_SENDGRID_FROM_NAME"] = "Blabbo",
            ["BLABBO_SENDGRID_FROM_EMAIL"] = "accounts@example.test",
            ["BLABBO_PUBLIC_BASE_URL"] = "https://staging.example.test"
        }).Build();
        var mail = new SendGridAccountEmail(client, config, NullLogger<SendGridAccountEmail>.Instance);

        Assert.IsTrue(await mail.SendAsync("user@example.test", "Verify your email", "Finish setting up Blabbo.",
            "/Account/Complete?purpose=register&token=test-token", "Verify email", default));
        Assert.AreEqual("https://api.sendgrid.com/v3/mail/send", handler.Url);
        Assert.AreEqual("Bearer test-mail-key", handler.Authorization);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.AreEqual("accounts@example.test", root.GetProperty("from").GetProperty("email").GetString());
        Assert.AreEqual("Blabbo", root.GetProperty("from").GetProperty("name").GetString());
        Assert.IsFalse(root.GetProperty("tracking_settings").GetProperty("click_tracking").GetProperty("enable").GetBoolean());
        Assert.IsFalse(root.GetProperty("tracking_settings").GetProperty("open_tracking").GetProperty("enable").GetBoolean());
        StringAssert.Contains(root.GetProperty("content")[0].GetProperty("value").GetString()!,
            "https://staging.example.test/Account/Complete?purpose=register&token=test-token");

        foreach (var (status,expected) in new[] {
            (HttpStatusCode.TooManyRequests, EmailSubmission.Retry),
            (HttpStatusCode.ServiceUnavailable, EmailSubmission.Retry),
            (HttpStatusCode.Forbidden, EmailSubmission.Failed)
        })
        {
            handler.Status = status;
            Assert.AreEqual(expected,await mail.SubmitAsync("user@example.test","test","test",null,null,default));
        }

        config["BLABBO_PUBLIC_BASE_URL"] = "http://staging.example.test";
        Assert.IsFalse(mail.Available);
    }

    private sealed class CaptureRequest : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Accepted;
        public string? Url { get; private set; }
        public string? Authorization { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.AbsoluteUri;
            Authorization = request.Headers.Authorization?.ToString();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status);
        }
    }
}
