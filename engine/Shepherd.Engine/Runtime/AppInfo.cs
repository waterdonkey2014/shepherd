namespace Shepherd.Engine.Runtime;

/// <summary>The game's own product and company names (Unity's Application.productName / companyName) and the window title made from them.
/// Read once from the game's Data/app.info -- the two lines a Unity player build writes: the company name, then the product name -- in the
/// game data folder the engine runs from (Program.GameData; on the Vita the card's data folder, where the kit puts the game's own app.info).
/// No file, or an empty line: "Shepherd" (a neutral name; the engine names no game of its own). Overrides for a test:
/// SHEPHERD_PRODUCT_NAME / SHEPHERD_COMPANY_NAME.</summary>
public static class AppInfo
{
    static string _product, _company; static bool _read; static readonly object _lk = new();
    public static string Product { get { Read(); return _product; } }
    public static string Company { get { Read(); return _company; } }
    /// <summary>The window title: "Shepherd — &lt;product&gt;", or "Shepherd" when the product name is unknown.</summary>
    public static string Title => Product == Fallback ? Fallback : $"Shepherd — {Product}";
    public const string Fallback = "Shepherd";
    /// <summary>Where the names came from, for the boot log.</summary>
    public static string Source { get; private set; } = "not read yet";
    static void Read()
    {
        if (_read) return;
        lock (_lk)
        {
            if (_read) return;
            string company = null, product = null;
            try
            {
                var f = System.IO.Path.Combine(Program.GameData ?? "", "app.info");
                if (System.IO.File.Exists(f))
                {
                    var lines = System.IO.File.ReadAllLines(f);
                    if (lines.Length > 0 && lines[0].Trim().Length > 0) company = lines[0].Trim();
                    if (lines.Length > 1 && lines[1].Trim().Length > 0) product = lines[1].Trim();
                    Source = "the game's app.info";
                }
                else Source = "no app.info in the game data: the neutral name";
            }
            catch (System.Exception e) { Source = "app.info unreadable (" + e.GetType().Name + "): the neutral name"; }
            if (Environment.GetEnvironmentVariable("SHEPHERD_PRODUCT_NAME") is { Length: > 0 } po) { product = po; Source += " + SHEPHERD_PRODUCT_NAME"; }
            if (Environment.GetEnvironmentVariable("SHEPHERD_COMPANY_NAME") is { Length: > 0 } co) { company = co; Source += " + SHEPHERD_COMPANY_NAME"; }
            _product = product ?? Fallback; _company = company ?? Fallback; _read = true;
        }
    }
    public static string Describe() => $"[app] product '{Product}', company '{Company}' ({Source})";
}
