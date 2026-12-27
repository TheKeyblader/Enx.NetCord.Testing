using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Commands;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>What <c>sweep</c> deletes, and that every scenario names what it creates so that it is found.</summary>
public sealed class SweepNameTests
{
    [Theory]
    [InlineData("probe-ur004-1", true)]
    [InlineData("probe-ur048 Bad", true)]
    [InlineData("probe", false)]
    [InlineData("probe_x", false)]
    [InlineData("probe-x", false)]
    [InlineData("probe-results", false)]
    [InlineData("probe-ur12", false)]
    [InlineData("my-probe-ur004", false)]
    public void IsOfARun_ChannelRoleOrCommand_AsksForTheNumberOfAPoint(string name, bool removed)
    {
        foreach (var kind in new[] { "channel", "role", "command", "global command" })
        {
            Assert.Equal(removed, SweepCommand.IsOfARun(kind, name));
        }
    }

    [Fact]
    public void Catalog_EveryResourceItAsksToCreate_IsOneSweepRemoves()
    {
        var checkedNames = 0;
        var missed = new List<string>();
        foreach (var scenario in ScenarioCatalog.Default.All)
        {
            var plan = ScenarioPlans.Build(scenario);
            var requests = plan
                .Setup.Select(s => s.Create)
                .Concat(plan.Steps.Select(s => s.Request).OfType<ProbeRequestSpec>())
                .Concat(plan.Steps.SelectMany(s => s.Series?.PerItem ?? []));
            foreach (var request in requests.Where(r => r.Method == HttpMethod.Post || r.Method == HttpMethod.Put))
            {
                var kind = (request.Method.Method, request.Route.Template) switch
                {
                    ("POST", "/guilds/{}/channels") => "channel",
                    ("POST", "/guilds/{}/roles") => "role",
                    (_, "/applications/{}/commands" or "/applications/{}/guilds/{}/commands") => "command",
                    ("POST", "/guilds/{}/emojis") => "emoji",
                    ("POST", "/applications/{}/emojis") => "application emoji",
                    ("POST", "/guilds/{}/stickers") => "sticker",
                    _ => null,
                };
                // A sticker is named by a field of its form.
                if (kind is "sticker" && request.Form?.Fields.FirstOrDefault(f => f.Key == "name").Value is { } sticker)
                {
                    checkedNames++;
                    if (!SweepCommand.IsOfARun(kind, sticker))
                    {
                        missed.Add($"{plan.Id}: {kind} {sticker}");
                    }
                }

                if (kind is null || request.Body?.ParseForPlan() is not { } body)
                {
                    continue;
                }

                // A bulk overwrite of commands sends an array.
                foreach (var item in (body as JsonArray)?.ToArray() ?? [body])
                {
                    // A body without a name, or with an empty one, is not judged: a command or a channel is then refused, but a role
                    // is created as "new role", which sweep leaves.
                    if (item is JsonObject created && created["name"]?.ToString() is { Length: > 0 } name)
                    {
                        checkedNames++;
                        if (!SweepCommand.IsOfARun(kind, name))
                        {
                            missed.Add($"{plan.Id}: {kind} {name}");
                        }
                    }
                }
            }
        }

        Assert.Empty(missed);
        Assert.True(checkedNames > 100, $"only {checkedNames} names were read");
    }
}
