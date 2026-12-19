// Cider loads this module from %APPDATA%\sh.cider.dotnet\plugins\<identifier>\plugin.js and calls
// setup() each time its UI loads. Lyrider registers the lyrider: protocol in its MSIX package and
// quits on a protocol launch while another copy runs, so opening it again is harmless.
const identifier = "io.github.ayor1337.lyrider-launcher";
const launchUri = "lyrider://launch";
// sessionStorage outlives a UI reload but not a Cider restart: launch once per Cider run.
const launchedKey = `${identifier}/launched`;

function launchLyrider() {
    if (sessionStorage.getItem(launchedKey) === "true") {
        return;
    }

    if (!window.chrome?.webview) {
        console.warn("[Lyrider Launcher] Not running in Cider for Windows; Lyrider was not started.");
        return;
    }

    sessionStorage.setItem(launchedKey, "true");

    // Since 4.1, Cider's OpenInBrowser host call silently drops anything but http(s), so let
    // WebView2 open the protocol. It asks the user first. A hidden frame keeps Cider's own page
    // from navigating; it stays in place because the prompt belongs to it.
    const frame = document.createElement("iframe");
    frame.hidden = true;
    frame.src = launchUri;
    document.body.append(frame);
}

export default {
    name: "Lyrider Launcher",
    identifier,
    description: "Starts Lyrider when Cider starts.",
    version: "1.1.0",
    pluginKitVersion: "1.0.0",
    setup() {
        launchLyrider();
    }
};
