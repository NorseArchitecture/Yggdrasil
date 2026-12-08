using System.Linq.Expressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;
using Norse.Abstractions.Backend;
using Norse.Abstractions.Contracts;
using Norse.Hosting.BrowserTesting;
using Norse.Primitives.Identifiers;
using Norse.Reference;
using Norse.Reference.Data.EntityFramework;

namespace Norse.Hosting.Web.Server.Tests.BrowserRuntime;

public sealed class WebServerBrowserFixture : IAsyncLifetime
{
	readonly WebServerBrowserHostFixture _host = new();

	internal Uri Origin => _host.Origin;

	public ValueTask InitializeAsync() => _host.InitializeAsync();

	internal Task<BrowserEvidence> OpenEvidenceAsync(string testName) =>
		_host.OpenEvidenceAsync(testName);

	internal static BrowserEvidencePolicy CreateEvidencePolicy() => new WebServerBrowserEvidencePolicy();

	public ValueTask DisposeAsync() => _host.DisposeAsync();
}

sealed class WebServerBrowserHostFixture : BrowserHostFixture<Program>
{
	protected override void ConfigureWebHost(IWebHostBuilder builder) =>
		builder.ConfigureTestServices(services =>
		{
			var row = Iso3166.All.Single(static row => row.Code is IsoCountryCode.UnitedStatesOfAmerica);
			DeterministicGuid id = new(Iso3166.Ids[IsoCountryCode.UnitedStatesOfAmerica]);
			CountryOrAreaView view = new()
			{
				Id = id,
				Code = row.Code,
				Alpha2 = row.Alpha2,
				Alpha3 = row.Alpha3,
				Name = row.Name,
				Classification = Classification.None,
			};

			var repository = Substitute.For<IReadRepository<CountryOrAreaView>>();
			repository
				.GetAsync(
					Arg.Any<Guid>(),
					Arg.Any<Expression<Func<CountryOrAreaView, CountryResponse>>>(),
					Arg.Any<CancellationToken>())
				.Returns(Outcome<CountryResponse>.Err(ErrorCategory.NotFound));
			repository
				.GetAsync(
					(Guid)id,
					Arg.Any<Expression<Func<CountryOrAreaView, CountryResponse>>>(),
					Arg.Any<CancellationToken>())
				.Returns(call => Task.FromResult(Outcome<CountryResponse>.Ok(
					call.Arg<Expression<Func<CountryOrAreaView, CountryResponse>>>().Compile()(view))));

			services.RemoveAll<IReadRepository<CountryOrAreaView>>();
			services.AddSingleton(repository);
		});
}

sealed class WebServerBrowserEvidencePolicy() : BrowserEvidencePolicy("Web.Server InteractiveAuto startup")
{
	int _acceptedDisconnectFailures;

	internal override bool IsExpectedRequestFailure(IRequest request)
	{
		if (_acceptedDisconnectFailures >= 1 ||
			request.Method != "POST" ||
			request.Failure != "net::ERR_ABORTED" ||
			!Uri.TryCreate(request.Url, UriKind.Absolute, out var requestUri) ||
			requestUri.AbsolutePath != "/_blazor/disconnect")
			return false;

		_acceptedDisconnectFailures++;
		return true;
	}
}
