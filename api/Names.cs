using System.Text.RegularExpressions;

public static class Names
{
    // Starting with a letter or digit also stops a name being read as an option.
    public static bool IsValid(string? name) =>
        name is not null && Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,62}\z");
}
