using Microsoft.AspNetCore.Mvc.Testing;
using Norse.Infrastructure.ServiceDefaults.AspNet;

namespace Norse.Hosting.Stories.Tests;

public sealed class StoriesServerTests(WebApplicationFactory<Program> factory)
	: IClassFixture<WebApplicationFactory<Program>>
{
	readonly HttpClient _client = factory.CreateClient();

	[Fact]
	async Task Root_serves_the_blazor_app_shell()
	{
		var response = await _client.GetAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		// Blazor Web's component-serialization boundary emits this marker only when the root component
		// rendered as an Interactive Server boundary -- a static or misrouted page never carries it.
		body.ShouldContain("<!--Blazor-Server-Component-State:");
	}

	[Fact]
	async Task Deep_client_route_falls_back_to_the_app_shell()
	{
		var response = await _client.GetAsync(new Uri("/some/deep/client/route", UriKind.Relative),
			TestContext.Current.CancellationToken);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		body.ShouldContain("<!--Blazor-Server-Component-State:");
	}

	// The asset host's probes are the one place a body assertion is load-bearing rather than
	// cosmetic: the catalog's catch-all route renders the app shell for any path, so a probe path that
	// never got mapped still answers 200 -- with the app shell. Only the body distinguishes a real probe from the
	// fallback swallowing it. The asset root (AddAssetHostServiceDefaults) registers the Norse.Probe
	// policy, and WebApplication adds the authorization middleware once it exists: before that, both
	// probes answered 500 ("The AuthorizationPolicy named: 'Norse.Probe' was not found").
	[Theory]
	[InlineData(HealthEndpoints.Liveness)]
	[InlineData(HealthEndpoints.Readiness)]
	async Task Probe_reports_healthy_rather_than_the_app_shell(string path)
	{
		var response = await _client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

		response.EnsureSuccessStatusCode();
		var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		body.ShouldBe("Healthy");
	}
}
