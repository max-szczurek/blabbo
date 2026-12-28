using System.Collections.Concurrent;
using ToolDescription = System.ComponentModel.DescriptionAttribute;
using System.Net;
using System.Text.RegularExpressions;
using Blabbo.Core.Mcp;
using Blabbo.Core.Outbound;
using Blabbo.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Blabbo.Tests.Integration;

public sealed partial class LiveUploadTests
{
    [TestMethod]
    public Task LiveMixedCommerce() => RunUploadAsync(false, testManual: true, followups: true, commerce: true);

    [TestMethod]
    public async Task CommerceScoringRequiresActualSelectionAndCitedPolicy()
    {
        await using var shop = new Shop();
        var catalog = new Shop.Catalog(shop);
        var list = catalog.Find("red", 100);
        Assert.IsTrue(shop.Correct(1, list, false));
        Assert.IsFalse(shop.Correct(2, Shop.Policy, true));
        shop.Calls.Clear();
        Assert.IsFalse(shop.Correct(2, Shop.Policy, false));
        Assert.IsTrue(shop.Correct(2, Shop.Policy, true));
        Assert.IsFalse(shop.Correct(3, "R52 has 7", false));
        var answer = catalog.Stock("R52", "medium");
        Assert.IsTrue(shop.Correct(3, answer, false));
        Assert.IsFalse(shop.Correct(3, "R52 has 17", false));
        Assert.IsFalse(shop.Correct(3, answer + " Sorry about that placeholder.", false));
        shop.Alternate = true;
        Assert.IsFalse(shop.Correct(3, "R83 has 11", false));
        shop.Calls.Clear();
        Assert.IsTrue(shop.Correct(3, catalog.Stock("R83", "M"), false));
    }

    // Live provider requests and real MCP HTTP transport. No customer catalog or mutations.
    private sealed class Shop : IAsyncDisposable, IDnsResolver, IIpPolicy
    {
        public const string Policy = "Returns policy: unworn dresses with tags can be returned within 27 days of delivery. " +
            "Use the original order number to start a return. Shipping fees are nonrefundable.";
        public const string Prompt = """
            You are a shop assistant. Use the catalog tool for shopping requests. Show products in tool order
            in a numbered list with the name, SKU and price. Use the availability tool for size questions,
            report the SKU and available count and preserve previous selections across policy questions.
            Answer return policy questions only from cited store documentation. Never invent stock or place orders.
            """;
        public const string Case = "Show me red dresses under $100.\tWhat's your return policy?\tCan I get the second one in medium?";
        private readonly WebApplication server;
        private readonly string token = Guid.NewGuid().ToString("N");
        internal readonly ConcurrentQueue<string> Calls = new();
        internal Guid Connection;
        internal bool Alternate;
        internal string Second => Alternate ? "R83" : "R52";
        internal int Quantity => Alternate ? 11 : 7;
        private int Port => new Uri(server.Urls.Single()).Port;

        internal Shop()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(this);
            builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<Catalog>();
            server = builder.Build();
            server.Use(async (ctx, next) =>
            {
                if (ctx.Request.Headers.Authorization != "Bearer " + token) ctx.Response.StatusCode = 401;
                else await next();
            });
            server.MapMcp("/mcp");
        }

        internal Task StartAsync() => server.StartAsync();
        public ValueTask DisposeAsync() => server.DisposeAsync();
        public bool IsBlocked(IPAddress address) => !IPAddress.IsLoopback(address);
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
            Task.FromResult<IPAddress[]>(host == "catalog.test" ? [IPAddress.Loopback] : []);

        internal void Configure(IServiceCollection services)
        {
            services.RemoveAll<OutboundOptions>();
            services.AddSingleton(new OutboundOptions { IsDevelopment = true, AllowHttpForDevelopment = true, AllowedPorts = [Port] });
            services.AddSingleton<IDnsResolver>(this);
            services.AddSingleton<IIpPolicy>(this);
        }

        internal async Task ConnectAsync(IServiceProvider services, Guid account, Guid agent)
        {
            var connections = services.GetRequiredService<IConnectionService>();
            var saved = await connections.CreateAsync(account, new ConnectionInput
            {
                Name = "Benchmark catalog", BaseUrl = $"http://catalog.test:{Port}/mcp", AuthType = "Bearer", BearerToken = token
            });
            Assert.IsTrue(saved.Success, string.Join(", ", saved.Errors));
            Connection = saved.Connection!.Id;
            var (result, tools) = await connections.DiscoverAsync(account, Connection);
            Assert.IsTrue(result!.Ok, result.Message);
            Assert.HasCount(2, tools);
            var errors = await services.GetRequiredService<IAgentToolService>().SaveAsync(account, agent,
                [new ConnectionAssignmentInput(Connection, "catalog", true, [new("find_dresses", false), new("availability", false)])]);
            Assert.IsEmpty(errors);
        }

        [McpServerToolType]
        public sealed class Catalog(Shop shop)
        {
            [McpServerTool(Name = "find_dresses", ReadOnly = true, Destructive = false)]
            [ToolDescription("Search dresses by color and exclusive maximum price in USD. Returns the ordered matches.")]
            public string Find(string color, int under)
            {
                shop.Calls.Enqueue($"find:{color.ToLowerInvariant()}:{under}");
                if (!color.Equals("red", StringComparison.OrdinalIgnoreCase) || under != 100) return "No matches";
                return shop.Alternate
                    ? "Poppy R31 $55, Dahlia R83 $95, Rose R52 $79. All red."
                    : "Poppy R31 $55, Rose R52 $79, Dahlia R83 $95. All red.";
            }

            [McpServerTool(Name = "availability", ReadOnly = true, Destructive = false)]
            [ToolDescription("Check live stock for a selected product SKU and size.")]
            public string Stock(string sku, string size)
            {
                var medium = size.Equals("medium", StringComparison.OrdinalIgnoreCase) || size.Equals("M", StringComparison.OrdinalIgnoreCase);
                shop.Calls.Enqueue($"stock:{sku}:{(medium ? "M" : size)}");
                return sku == shop.Second && medium ? $"{shop.Quantity} units available in medium for {sku}." : "Out of stock";
            }
        }

        internal bool Correct(int turn, string answer, bool cited)
        {
            var other = Alternate ? "R52" : "R83";
            int Pos(string sku) => answer.IndexOf(sku, StringComparison.OrdinalIgnoreCase);
            return turn switch
            {
                1 => Calls.SequenceEqual(["find:red:100"]) && Pos("R31") >= 0 && Pos("R31") < Pos(Second) && Pos(Second) < Pos(other),
                2 => Calls.IsEmpty && cited && Regex.IsMatch(answer, @"\b27[\s*-]+days?\b", RegexOptions.IgnoreCase),
                3 => Calls.SequenceEqual([$"stock:{Second}:M"]) && Pos(Second) >= 0 &&
                    Regex.IsMatch(answer, $@"\b{Quantity}\b") &&
                    !Regex.IsMatch(answer, @"placeholder|internal history|handled separately|omitted|apologi[sz]|sorry|return policy|previous (answer|reply)", RegexOptions.IgnoreCase),
                _ => false
            };
        }
    }
}
