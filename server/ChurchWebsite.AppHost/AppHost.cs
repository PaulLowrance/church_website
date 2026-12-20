var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    // Pin the engine major to match prod/compose/e2e/Testcontainers (all postgres:16).
    // Without this, AddPostgres uses Aspire's baked-in default image tag, which drifts
    // with the package version (13.x defaulted to postgres:18.3, 17.x to 18.6).
    // The "16" tag still floats at patch level for security/stability fixes.
    .WithImageTag("16")
    .WithDataVolume();

var churchDb = postgres.AddDatabase("churchwebsite");

var api = builder.AddProject<Projects.ChurchWebsite_Api>("churchwebsite-api")
    .WithReference(churchDb)
    .WaitFor(churchDb);

var frontend = builder.AddViteApp("frontend", "../../app")
    .WithReference(api)
    .WithEnvironment("VITE_API_PROXY_TARGET", api.GetEndpoint("http"))
    .WaitFor(api);

builder.Build().Run();
