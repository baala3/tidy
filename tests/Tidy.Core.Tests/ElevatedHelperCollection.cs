namespace Tidy.Core.Tests;

/// <summary>
/// Tests that swap the static <c>ElevatedSession.Launch</c> hook to run the helper in-process. They
/// share one collection so xUnit never runs two of them at once and one test's fake replaces another's.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ElevatedHelperCollection
{
    public const string Name = "Elevated helper";
}
