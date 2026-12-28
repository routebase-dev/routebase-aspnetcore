# Routebase.AspNetCore

Stop the OpenAPI document of your ASP.NET Core API from drifting away from the code. Every build
writes it as JSON and YAML, and your app serves a beautiful interactive API reference for it.
Connected to Routebase, the same build lints and rates the API, sets up a mock server and smoke
tests, and fails when a change breaks the contract. It works with Microsoft.AspNetCore.OpenApi,
Swashbuckle and NSwag.

![The API reference that the app serves, with the endpoint "Get an order", its responses, a cURL request and the request playground](https://raw.githubusercontent.com/routebase-dev/routebase-aspnetcore/main/docs/api-reference.png)

## Getting started

Add the package to your app:

```bash
dotnet add package Routebase.AspNetCore
```

After `dotnet build`, the document sits in `obj/`, for example as `obj/MyApi.json` and
`obj/MyApi.yaml`. The package brings `Microsoft.Extensions.ApiDescription.Server`, the build-time
generation from Microsoft, which consists of build files. So it adds no runtime dependency to your
app.

To write the document, the build starts your app without its runtime configuration.
[Writing the document on build](https://docs.routebase.dev/routebase-for-aspnet-core/#writing-the-document-on-build)
shows how to skip a registration that needs a secret.

## API reference

Map the reference page in `Program.cs`:

```csharp
using Routebase.AspNetCore;

app.MapRoutebaseApiReference();
```

The page is served at `/routebase` in a light and a dark theme. It shows the document written at
build time, so it needs no runtime document route, and its request playground calls your API from
the browser. On `localhost`, the page also shows the menu **Open in Routebase**, which takes your
document to Routebase for a rating, a mock server, published docs or smoke tests.

While your app runs in Development, the page also lets the Routebase app call your API from the
browser. It answers CORS for that one origin and never allows credentials. So a test run you start
in the Routebase web app reaches your app on `localhost`. Set `options.Cors = RoutebaseCors.Never`
to leave CORS to your app alone.

## Connecting a build to Routebase

Link the document to a spec of your Routebase project in the project file:

```xml
<PropertyGroup>
  <RoutebaseProject>3f2b6c1e-0000-0000-0000-000000000000</RoutebaseProject>
</PropertyGroup>
<ItemGroup>
  <RoutebaseSpecLink Include="Orders API" />
</ItemGroup>
```

The API key comes only from the environment variable `ROUTEBASE_API_KEY`, so it cannot be committed
by accident. Every CI build of the default branch then pushes the document into the draft of the
spec, and the build reports what Routebase found:

- The API rating and the style-guide report show in the build log and in the error list of your
  IDE. The rating is part of the Routebase Pro plan.
- The first push into an empty spec sets up a mock server with rules and smoke tests, as far as the
  key's permissions allow.
- A breaking change against the draft fails the build, and the error links to the page in Routebase
  where you decide.

A pull request build pushes nothing. With the key set, it previews what the push would change.

## Requirements

- .NET 10 or .NET 11
- An app that describes its endpoints with Microsoft.AspNetCore.OpenApi, Swashbuckle or NSwag
- For a connected build, an API key with `specs:read`, `specs:write` and `specs:delete`

Writing the document and serving the reference need no Routebase account.

## Samples

Each sample is a small app that you can clone and run without a Routebase account:

- [MinimalApi](https://github.com/routebase-dev/routebase-aspnetcore/tree/main/samples/MinimalApi) describes minimal APIs with
  Microsoft.AspNetCore.OpenApi. The build reads the responses from the `Results` calls.
- [Controllers](https://github.com/routebase-dev/routebase-aspnetcore/tree/main/samples/Controllers) describes controller actions with
  Microsoft.AspNetCore.OpenApi.
- [Swashbuckle](https://github.com/routebase-dev/routebase-aspnetcore/tree/main/samples/Swashbuckle) uses the package in an app with Swashbuckle.
- [NSwag](https://github.com/routebase-dev/routebase-aspnetcore/tree/main/samples/NSwag) uses the package in an app with NSwag.

## Documentation

The guide [Routebase for ASP.NET Core](https://docs.routebase.dev/routebase-for-aspnet-core/) covers
everything else, from describing responses and the options of the reference page to every setting
and every build message.

## Feedback

Send questions and feedback to support@routebase.dev.

## License

Routebase.AspNetCore is licensed under the MIT license, see `LICENSE.txt` in the package. The
licenses of its third-party components are in `THIRD-PARTY-NOTICES.txt`, which the reference page
also serves at `/routebase/THIRD-PARTY-NOTICES.txt`.
