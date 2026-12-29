using System.Globalization;
using System.Text;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The permission points UR-209, UR-210, UR-212 and UR-213, and what they added to the model.</summary>
public sealed class PermissionContentScenarioTests
{
    private const ulong SendPolls = 1UL << 49;

    [Fact]
    public void Render_PermissionMask_IsHexadecimalInThePlanAndDecimalOnTheWire()
    {
        ProbeJson body = $$"""{"deny": {{new PermissionMask(SendPolls)}} }""";

        Assert.Equal("""{"deny": "0x2000000000000" }""", body.RenderForPlan());
        Assert.Equal("""{"deny": "562949953421312" }""", body.Render(reference => reference.Label));
    }

    [Theory]
    [InlineData(123456789012345678UL)]
    [InlineData(100000000000000004UL)]
    [InlineData(1UL << 53)]
    [InlineData(1UL << 47)]
    public void PermissionMask_BitThatIsNoPermission_IsRefusedWithoutShowingTheValue(ulong bits)
    {
        var refusal = Assert.Throws<ScenarioException>(() => new PermissionMask(bits));

        Assert.DoesNotContain(bits.ToString(CultureInfo.InvariantCulture), refusal.Message);
    }

    [Theory]
    [InlineData("UR-209")]
    [InlineData("UR-210")]
    [InlineData("UR-212")]
    [InlineData("UR-213")]
    [InlineData("UR-214")]
    public void Plan_PermissionPoint_WritesNoLiteralId(string id)
    {
        var text = PlanRenderer.Render(PlanOf(id));

        Assert.DoesNotMatch(@"\d{15,}", text);
    }

    [Theory]
    [InlineData("UR-210")]
    [InlineData("UR-213")]
    public void Plan_PointAboutMentions_SendsNoLiveEveryoneAndUsesNoException(string id)
    {
        var requests = PlanOf(id).Steps.Where(step => step.Request is not null).Select(step => step.Request!).ToList();

        Assert.All(requests, request => Assert.Null(request.Exemption));
        Assert.All(requests, request => Assert.DoesNotContain("@everyone", request.Body?.RenderForPlan() ?? string.Empty));
    }

    [Theory]
    [InlineData("UR-209")]
    [InlineData("UR-210")]
    [InlineData("UR-212")]
    [InlineData("UR-213")]
    [InlineData("UR-214")]
    public void Plan_PermissionPoint_DeletesEveryChannelItCreates(string id)
    {
        var created = PlanOf(id)
            .Steps.Where(step => step.Request is { } request && request.Method == HttpMethod.Post)
            .Where(step => step.Request!.Route.Template.EndsWith("/channels", StringComparison.Ordinal))
            .Where(step => step.Request!.Route.Template.StartsWith("/guilds/", StringComparison.Ordinal));

        Assert.All(created, step => Assert.NotNull(step.Cleanup));
    }

    // UR-214: a bot that does not see a channel can neither edit its overwrites nor delete it, so it must be able to get the view
    // back without them: by removing a role it gave itself.
    [Fact]
    public void Plan_Ur214_HidesOnlyThroughRolesOfTheRun()
    {
        var plan = PlanOf("UR-214");
        var roles = plan.Setup.Where(item => item.Create.Route.Template.EndsWith("/roles", StringComparison.Ordinal)).ToList();
        var temporary = roles.Select(item => item.Reference.Label).ToList();
        var requests = plan.Steps.Where(step => step.Request is not null).Select(step => step.Request!).ToList();

        // No role of the run is given any permission, and no request edits a role or the permissions of a member.
        Assert.Equal(3, temporary.Count);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Patch && !request.Route.Template.StartsWith("/webhooks/"));
        var overwrites = requests.Where(request => request.Route.Template.Contains("/permissions/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, overwrites.Count);
        Assert.All(overwrites, request =>
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Contains(temporary, label => request.Route.Render().EndsWith("/permissions/" + label, StringComparison.Ordinal));
        });
        var denied = requests
            .Where(request => request.Body?.RenderForPlan().Contains("permission_overwrites", StringComparison.Ordinal) == true)
            .ToList();
        Assert.Equal(2, denied.Count);
        Assert.All(denied, request =>
            Assert.Contains(temporary, label =>
                request.Body!.RenderForPlan().Replace(" ", string.Empty).Contains($"\"id\":\"{label}\"", StringComparison.Ordinal)
            )
        );

        // Every role the bot gives itself is registered to be taken back.
        var given = plan.Steps.Where(step =>
            step.Request is { } request
            && request.Method == HttpMethod.Put
            && request.Route.Template.Contains("/members/", StringComparison.Ordinal)
        );
        Assert.Equal(3, given.Count());
        Assert.All(given, step => Assert.Equal(HttpMethod.Delete, step.Cleanup!.Method));
    }

    [Fact]
    public void SilentOggOpus_IsAnOggStreamOfThreePages()
    {
        var bytes = GeneratedAudio.SilentOggOpus();
        var text = Encoding.Latin1.GetString(bytes);

        Assert.StartsWith("OggS", text, StringComparison.Ordinal);
        Assert.Equal(3, text.Split("OggS").Length - 1);
        Assert.Contains("OpusHead", text, StringComparison.Ordinal);
        Assert.Contains("OpusTags", text, StringComparison.Ordinal);
        Assert.Equal(127, bytes.Length);
    }

    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
}
