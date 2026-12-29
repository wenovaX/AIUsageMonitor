using System.Net;
using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

// The browser can confirm authorization only. The app verifies the account afterwards.
internal static class OAuthResultPage
{
    internal static string Render(string provider, bool success, string nonce)
    {
        var heading = WebUtility.HtmlEncode(success
            ? LocalizationManager.Format("oauth.callback_success", provider)
            : LocalizationManager.Format("oauth.callback_failed", provider));
        var detail = WebUtility.HtmlEncode(success
            ? LocalizationManager.Text("oauth.return") : LocalizationManager.Text("oauth.retry"));
        using var stream = typeof(OAuthResultPage).Assembly.GetManifestResourceStream("AIUsageMonitor.WorkspaceFlight");
        using var reader = stream == null ? null : new StreamReader(stream);
        string scene = reader?.ReadToEnd() ?? "";
        return $$"""
            <!doctype html>
            <html lang="{{LocalizationManager.ActiveLanguage}}">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <title>{{heading}} · AIUsageMonitor</title>
              <link rel="icon" href="data:,">
              <script nonce="{{nonce}}">history.replaceState(null,"",location.pathname)</script>
              <style>
                * { box-sizing:border-box }
                body { margin:0; min-height:100vh; min-height:100svh; padding:24px 16px;
                  display:grid; grid-template-columns:minmax(0,1fr); place-items:center;
                  color:#f5f8ff; font:16px/1.55 system-ui,"Malgun Gothic",sans-serif;
                  background:radial-gradient(ellipse at 50% 35%,#222848 0%,#101626 48%,#090e19 90%) }
                main { text-align:center; width:min(100%,540px); min-width:0; word-break:keep-all }
                header { display:flex; justify-content:center; align-items:center; gap:10px;
                  margin-bottom:24px; font-size:18px; letter-spacing:-.5px; font-weight:600 }
                header span { color:#a9caff }
                article { background:#111827; border-radius:28px; overflow:hidden;
                  box-shadow:0 24px 80px #03081388,0 0 0 1px #c7d7ff20 }
                .scene svg { display:block; width:100%; height:auto }
                @media (prefers-color-scheme:light) {
                  body { background:radial-gradient(ellipse at 50% 35%,#fff 10%,#edf2ff 62%,#dce8f5); color:#192748 }
                  header span { color:#365dbc }
                  article { background:#fff; box-shadow:0 22px 64px #33497724,0 0 0 1px #4d629a18 }
                  article .seal { box-shadow:0 0 0 7px #fff,0 5px 32px #27549729 }
                  article p { color:#495c79 }
                }
                .seal { margin:-35px auto 0; position:relative; display:grid; place-items:center;
                  width:58px; height:58px; border-radius:50%; color:#102138; background:{{(success ? "#97efda" : "#ffb6ac")}};
                  box-shadow:0 0 0 7px #111827,0 0 32px #95e4ee33 }
                .divider { display:flex; gap:6px; justify-content:center; align-items:center; margin:0 auto 26px; color:#7595d8 }
                .divider::before,.divider::after { content:""; height:1px; width:42px; background:linear-gradient(90deg,transparent,currentColor) }
                .divider::after { transform:rotate(180deg) }
                .divider i { width:5px; height:5px; transform:rotate(45deg); background:currentColor }
                h1 { margin:22px 12px 10px; font-size:clamp(20px,5.3vw,29px); letter-spacing:-.04em; line-height:1.3 }
                p { margin:0 auto; padding:0 24px 24px; max-width:460px; font-size:15px; color:#bdc9df; text-wrap:balance }
                @media(prefers-reduced-motion:no-preference) {
                  .plane { animation:float 4s ease-in-out infinite alternate }
                  .stars { animation:blink 2.4s ease-in-out infinite alternate }
                  .seal path { stroke-dasharray:50; animation:draw .7s ease-out both }
                }
                @keyframes float { to { transform:translate(4px,-6px) } }
                @keyframes blink { to { opacity:.42 } }
                @keyframes draw { from { stroke-dashoffset:50 } to { stroke-dashoffset:0 } }
              </style>
            </head>
            <body>
              <main>
                <header>
                  <svg width="31" height="31" viewBox="0 0 64 64" fill="none" stroke-linecap="round" aria-hidden="true">
                    <rect x="3" y="3" width="58" height="58" rx="15" fill="#131e2b" stroke="#415367" stroke-width="2"/>
                    <path d="M19 45a18 18 0 1 1 26 0" stroke="#9af0db" stroke-width="5"/>
                    <path d="m30 36 10-11" stroke="#bbd3ff" stroke-width="5"/>
                  </svg>
                  <div>AI<span>Usage</span>Monitor</div>
                </header>
                <article>
                  <div class="scene" aria-hidden="true">{{scene}}</div>
                  <div class="seal" aria-hidden="true">
                    <svg width="32" height="32" viewBox="0 0 32 32" fill="none" stroke="currentColor"
                         stroke-width="3.5" stroke-linecap="round" stroke-linejoin="round">
                      <path d="{{(success ? "M6 16l7 7L26 9" : "M8 8l16 16M8 24 24 8")}}"/>
                    </svg>
                  </div>
                  <h1>{{heading}}</h1>
                  <p>{{detail}}</p>
                  <div class="divider" aria-hidden="true"><i></i></div>
                </article>
              </main>
            </body>
            </html>
            """;
    }
}
