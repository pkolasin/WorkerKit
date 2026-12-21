namespace WorkerKit.Hosting.Validation;

/// <summary>
/// Builds the same failure text <c>ValidateDataAnnotations</c> writes, without reflecting over the options type.
/// </summary>
internal static class DataAnnotationFailures
{
    public static void Required(List<string> failures, string typeName, string memberName, string? value, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add(Format(typeName, memberName, errorMessage));
        }
    }

    public static void Range(List<string> failures, string typeName, string memberName, int value, int minimum, int maximum, string errorMessage)
    {
        if (value < minimum || value > maximum)
        {
            failures.Add(Format(typeName, memberName, errorMessage));
        }
    }

    public static string Format(string typeName, string memberName, string errorMessage) =>
        "DataAnnotation validation failed for '"
        + typeName
        + "' members: '"
        + memberName
        + "' with the error: '"
        + errorMessage
        + "'.";
}
