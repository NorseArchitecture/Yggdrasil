using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Norse.AuthN.Components;
using Norse.Hosting.Web.Client;
using Norse.Hosting.Web.Components;
using Norse.Infrastructure.Components.Theme.FluentUI;

// <summary>
// ARCHITECTURE NOTE — READ BEFORE ADDING CODE HERE
//
// This project (Microsoft.NET.Sdk.BlazorWebAssembly) is a WASM host shell ONLY.
// Do not add components, pages, services, or business logic to this project.
// The only thing that belongs in Program.cs (and this project generally) is
// dependency injection wire-up — registering services, configuring the host,
// and bootstrapping the app.
//
// Components go in one of two places instead:
//   - Norse.Hosting.Web.Server       -> components with server-side dependencies
//   - Norse.Hosting.Web.Components   -> components with no server-side dependencies
//
// If you're about to drop a .razor file, a service implementation, or any
// non-DI logic into this project, stop and move it to the correct project
// above instead.
// </summary>
var builder = WebAssemblyHostBuilder.CreateDefault(args);

// AddNorseClientComponents() (Midgard's generated client-side discovery, Task 14) replaces the
// hand-rolled AddScoped<IValidator<...>> registrations and the RoutesAdditionalAssemblies singleton
// this block used to carry: Heimdall's wire-request validators and the routable Login/Register
// assembly (AuthN.Components.FluentUI) are both discovered at compile time from what this project
// actually references — adding a validator or a routed component anywhere upstream needs no edit
// here anymore.
//
// AddNorsePolicies() (Midgard's generated client-side policy registration) mirrors the server's: every
// [NorsePolicy] declaration in the reference set, registered once — the WASM router evaluates
// [Authorize(Policy = …)] and throws on an unknown name. It bootstraps over AddNorseClientAuthorization()
// (AddAuthorizationCore() plus the client lane handlers), so nothing registers authorization ahead of it.
builder.Services
	.AddNorsePolicies()
	.AddCascadingAuthenticationState()
	.AddAuthenticationStateDeserialization()
	.AddNorseFluentUiTheme()
	.AddNorseClientComponents()
	.AddNorseSessionTransition()
	// Heimdall's ManageLayout nests inside the host's shell through IAppShellLayout; a WASM render of a
	// Manage page without this registration fails to activate the layout. One call, shared with the server.
	.AddNorseAppShellLayout();

// gRPC-Web rides ordinary HTTP/1.1 — no HTTP/2-specific configuration needed in the browser.
// One channel, not one per service: every Norse gRPC service this client talks to (IAuthenticationService,
// IIdentityService, IReferenceService) is hosted in the same Hosting.Web.Server process at the same base
// address, and AddNorseGrpcClients (Midgard's generated client wiring) registers a proxy for every
// contract it discovers in this compilation over the single channel handed to it.
#pragma warning disable CA2000 // The channel owns its handler chain for the application's lifetime — WASM hosts never tear it down.
var norseChannel = GrpcChannel.ForAddress(
	builder.HostEnvironment.BaseAddress,
	new GrpcChannelOptions
	{
		HttpHandler = new GrpcWebHandler(
			GrpcWebMode.GrpcWeb,
			new BrowserCredentialsHandler { InnerHandler = new HttpClientHandler() })
	});
#pragma warning restore CA2000
builder.Services.AddNorseGrpcClients(norseChannel); // generated, Task 14

await builder
	.Build()
	.RunAsync()
	.ConfigureAwait(false);
