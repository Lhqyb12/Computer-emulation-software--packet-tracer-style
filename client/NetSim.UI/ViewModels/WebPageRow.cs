namespace NetSim.UI.ViewModels;   // the "address" of this file: the ViewModels part of the UI layer

// Step 25: ONE page of a Server's web server, as the panel shows it - its path (also for Remove) and the start of its text.
// "sealed record" = two rows with the same values are EQUAL - so the panel skips rebuilding an unchanged list
public sealed record WebPageRow(
    string Path,          // e.g. "/grades"
    string PreviewText);  // e.g. "Math 95, English 88..." (the first characters, on one line)
