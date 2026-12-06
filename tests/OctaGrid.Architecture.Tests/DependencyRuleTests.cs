namespace OctaGrid.Architecture.Tests;

/// <summary>
/// The dependency rules of the solution map in <c>AGENTS.md</c>. A rule broken here would let the UI depend on
/// where the backend runs, or let the SDK and connectors depend on the app's wire contract, which blocks Remote
/// mode and third-party connectors without a compile error to show it.
/// </summary>
public sealed class DependencyRuleTests
{
    private const string BuiltInConnectors = "src/Connectors/*";
    private const string AgentHosting = "OctaGrid.Agent.Hosting";
    private const string SqliteProvider = "OctaGrid.Data.Sqlite";

    private static readonly SolutionGraph Graph = SolutionGraph.Instance;

    private static readonly string[] ClientHosts = ["OctaGrid.Client", "OctaGrid.Client.Contracts", "OctaGrid.Client.Local"];

    private static readonly (string Project, string[] Forbidden)[] Rules =
    [
        ("OctaGrid.Client",
            ["OctaGrid.Application", "OctaGrid.Data", SqliteProvider, "OctaGrid.Agent.Core", AgentHosting,
                "OctaGrid.Client.Local", "OctaGrid.Extensions.Abstractions", BuiltInConnectors]),
        ("OctaGrid.Client.Contracts",
            ["OctaGrid.Application", "OctaGrid.Data", SqliteProvider, "OctaGrid.Agent.Core", AgentHosting,
                "OctaGrid.Client.Local", "OctaGrid.Client", "OctaGrid.Extensions.Abstractions", BuiltInConnectors]),
        ("OctaGrid.Extensions.Abstractions", ["OctaGrid.Protocol"]),
        ("OctaGrid.Connectors.BambuLab", ["OctaGrid.Protocol"]),
        ("OctaGrid.Connectors.Moonraker", ["OctaGrid.Protocol"]),
        ("OctaGrid.Agent.Core",
            ["OctaGrid.Data", SqliteProvider, "OctaGrid.Application", .. ClientHosts, BuiltInConnectors]),
        (AgentHosting, ["OctaGrid.Data", SqliteProvider, "OctaGrid.Application", .. ClientHosts]),
        ("OctaGrid.Application",
            [SqliteProvider, "OctaGrid.Agent.Core", AgentHosting, "OctaGrid.Extensions.Abstractions", .. ClientHosts,
                BuiltInConnectors]),
        ("OctaGrid.Data", [SqliteProvider, "OctaGrid.Protocol", "OctaGrid.Application", "OctaGrid.Agent.Core", .. ClientHosts]),
    ];

    public static TheoryData<string, string[]> ForbiddenReach()
    {
        var data = new TheoryData<string, string[]>();
        foreach (var (project, forbidden) in Rules)
        {
            data.Add(project, forbidden);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ForbiddenReach))]
    public void A_project_does_not_reach_projects_its_layer_must_not_know(string project, string[] forbidden)
    {
        var reached = Graph.AllReferences(project).Where(name => IsAny(name, forbidden)).Order(StringComparer.Ordinal);

        Assert.Empty(reached);
    }

    [Theory]
    [InlineData("OctaGrid.Extensions.Models")]
    [InlineData("OctaGrid.Protocol", "OctaGrid.Extensions.Models")]
    [InlineData("OctaGrid.PrintFiles", "OctaGrid.Extensions.Models")]
    [InlineData("OctaGrid.Connectors.BambuLab", "OctaGrid.Extensions.Abstractions", "OctaGrid.Extensions.Models", "OctaGrid.PrintFiles")]
    [InlineData("OctaGrid.Connectors.Moonraker", "OctaGrid.Extensions.Abstractions", "OctaGrid.Extensions.Models")]
    public void A_shared_contract_project_references_only_what_it_may(string project, params string[] allowed)
    {
        var extra = Graph.DirectReferences(project).Except(allowed).Order(StringComparer.Ordinal);

        Assert.Empty(extra);
    }

    [Fact]
    public void Only_Agent_Hosting_references_the_built_in_connectors()
    {
        var connectors = Graph.Projects.Where(p => p.IsBuiltInConnector).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        var referencing = Graph.Projects.Where(p => p.IsProduct && p.References.Overlaps(connectors)).Select(p => p.Name);

        Assert.Equal(new[] { AgentHosting }, referencing);
    }

    [Fact]
    public void Only_Client_Local_references_the_SQLite_provider()
    {
        var referencing = Graph.Projects.Where(p => p.IsProduct && p.References.Contains(SqliteProvider)).Select(p => p.Name);

        Assert.Equal(new[] { "OctaGrid.Client.Local" }, referencing);
    }

    [Fact]
    public void Every_project_the_rules_name_is_in_the_solution()
    {
        var named = Rules
            .SelectMany(rule => rule.Forbidden.Prepend(rule.Project))
            .Where(name => name != BuiltInConnectors)
            .Distinct(StringComparer.Ordinal);

        Assert.All(named, name => Assert.True(Graph.Contains(name), $"{name} is not in the solution."));
        Assert.Contains(Graph.Projects, p => p.IsBuiltInConnector);
    }

    private static bool IsAny(string name, string[] patterns) =>
        patterns.Any(pattern => pattern == BuiltInConnectors
            ? Graph.Projects.Any(p => p.Name == name && p.IsBuiltInConnector)
            : pattern == name);
}
