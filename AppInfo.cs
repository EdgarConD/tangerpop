using System.IO;
using System.Reflection;

namespace ChineseView;

public static class AppInfo
{
    /// <summary>The name that people see. The data folder and the project keep their own.</summary>
    public const string Name = "Tangerpop";

    /// <summary>A form for problems and ideas. It has to be a repository that everyone can see.</summary>
    public const string FeedbackAddress = "https://github.com/EdgarConD/tangerpop/issues/new/choose";

    public const string DonationAddress = "https://ko-fi.com/edgarcond";

    /// <summary>The page of Windows with the button to add voices.</summary>
    public const string VoicesAddress = "ms-settings:speech";

    /// <summary>The licenses and authors of everything that comes with the program.</summary>
    public static readonly string NoticesPath = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.md");

    // Both are in the project file.
    public static string Version => typeof(AppInfo).Assembly.GetName().Version!.ToString(3);

    public static string Copyright => typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;
}
