using System.Windows.Automation;
namespace Faemyr;

public partial class MainWindow
{
    void UpdateSearchPrompt()
    {
        // Search covers the whole library, whichever page is open.
        string prompt = L.T("sanatçı, albüm veya parça ara");
        Search.Tag = topSearchExpanded ? prompt : L.T("Bul");
        AutomationProperties.SetHelpText(Search, prompt);
    }
}
