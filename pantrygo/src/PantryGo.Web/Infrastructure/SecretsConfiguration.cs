using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace PantryGo.Web.Infrastructure;

/// <summary>
/// Adds the optional secrets file that holds the SQL Server connection string (and other secrets) on servers where
/// environment variables cannot be set, such as shared hosting:
/// <list type="bullet">
/// <item><c>appsettings.Secrets.json</c> in the content root (git-ignored and excluded from publishing, so a redeploy
/// never overwrites it; IIS never serves it because web.config hides it), or</item>
/// <item>the file named by the environment variable <c>PANTRYGO_SECRETS_FILE</c> (for example outside the web root).</item>
/// </list>
/// It is inserted just before the environment-variable sources, so environment variables and the command line still win.
/// </summary>
public static class SecretsConfiguration
{
    public const string FileName = "appsettings.Secrets.json";
    public const string PathVariable = "PANTRYGO_SECRETS_FILE";

    public static void Add(ConfigurationManager config, IHostEnvironment env)
    {
        var path = Environment.GetEnvironmentVariable(PathVariable) is { Length: > 0 } p
            ? Path.GetFullPath(p, env.ContentRootPath)
            : Path.Combine(env.ContentRootPath, FileName);
        if (!Directory.Exists(Path.GetDirectoryName(path))) return;
        IConfigurationBuilder builder = config;
        var index = builder.Sources.ToList().FindIndex(s => s is EnvironmentVariablesConfigurationSource);
        var source = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
        {
            Path = Path.GetFileName(path),
            Optional = true,
            ReloadOnChange = false,
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetDirectoryName(path)!),
        };
        if (index < 0) builder.Sources.Add(source);
        else builder.Sources.Insert(index, source);
    }
}
