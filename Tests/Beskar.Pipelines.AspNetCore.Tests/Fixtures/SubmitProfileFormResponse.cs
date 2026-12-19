namespace Beskar.Pipelines.AspNetCore.Tests.Fixtures;

public sealed record SubmitProfileFormResponse(
   string Tenant,
   string Name,
   int Age,
   TestPriority Priority,
   string? Bio,
   int FileCount,
   string FirstFileContent);
