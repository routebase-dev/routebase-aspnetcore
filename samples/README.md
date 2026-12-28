# Samples

Four small ASP.NET Core apps that use the published package. None of them needs a Routebase account.

| Sample | Describes the API with | Shows |
|---|---|---|
| [MinimalApi](MinimalApi) | Microsoft.AspNetCore.OpenApi | Responses that the build reads from `Results` calls |
| [Controllers](Controllers) | Microsoft.AspNetCore.OpenApi | Controller actions with declared responses |
| [Swashbuckle](Swashbuckle) | Swashbuckle | The same build with an app that uses Swashbuckle |
| [NSwag](NSwag) | NSwag | The same build with an app that uses NSwag |

Run a sample with the .NET 10 SDK and open `/routebase` on the address it prints.

```bash
cd MinimalApi
dotnet run
```

The build writes the OpenAPI document to `obj/`, for example as `obj/MinimalApi.json` and `obj/MinimalApi.yaml`. The first local build also shows the hint `RB1107`, which names what a link to Routebase adds. Set `RoutebaseHint` to `false` in the project file to hide it.
