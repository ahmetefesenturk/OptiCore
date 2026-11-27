namespace OptiCore.Core.Infrastructure;

public static class CoreLocalization
{
    public static bool IsEnglish { get; set; }

    public static string Pick(string tr, string en) => IsEnglish ? en : tr;
}
