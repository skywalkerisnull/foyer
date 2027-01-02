using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;

namespace Foyer.Tests;

/// <summary>
/// Where the containers of an integration suite are: on Docker's usual network, or on the one that FOYER_TEST_NETWORK names, so that suites beside each other or beside something else don't share one.
/// It has to be there already, and not an --internal one, as the tests reach them by published ports. Each container says it just before Build.
/// </summary>
internal static class TestNetwork
{
    public const string Variable = "FOYER_TEST_NETWORK";

    public static TBuilder OnTestNetwork<TBuilder, TContainer, TSaid>(this IContainerBuilder<TBuilder, TContainer, TSaid> container)
        where TContainer : IContainer where TSaid : IContainerConfiguration =>
        Environment.GetEnvironmentVariable(Variable) is { } name && !string.IsNullOrWhiteSpace(name) ? container.WithNetwork(name.Trim()) : (TBuilder)container;
}
