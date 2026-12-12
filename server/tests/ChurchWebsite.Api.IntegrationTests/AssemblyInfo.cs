using Xunit;

// Integration tests share a single PostgreSQL container and file-storage
// directories per fixture, so test classes must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
