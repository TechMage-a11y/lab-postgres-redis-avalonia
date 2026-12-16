var target = Argument("target", "Build");
var configuration = Argument("configuration", "Release");

Task("Clean")
    .Does(() => CleanDirectory("./ProductCatalog/bin"));

Task("Infra")
    .Description("Поднять PostgreSQL и Redis через Docker Compose")
    .Does(() =>
    {
        var exitCode = StartProcess("docker", new ProcessSettings
        {
            Arguments = "compose up -d"
        });
        if (exitCode != 0)
            throw new CakeException("docker compose up завершился с ошибкой");
    });

Task("Restore")
    .IsDependentOn("Clean")
    .Does(() => DotNetRestore("./ProductCatalog/ProductCatalog.csproj"));

Task("Build")
    .IsDependentOn("Restore")
    .Does(() => DotNetBuild("./ProductCatalog/ProductCatalog.csproj", new DotNetBuildSettings
    {
        Configuration = configuration,
        NoRestore = true
    }));

Task("Run")
    .Description("Запуск приложения при поднятой инфраструктуре")
    .IsDependentOn("Infra")
    .IsDependentOn("Build")
    .Does(() => StartProcess("dotnet", new ProcessSettings
    {
        Arguments = $"run --project ./ProductCatalog/ProductCatalog.csproj -c {configuration} --no-build"
    }));

Task("Default")
    .IsDependentOn("Build");

RunTarget(target);
