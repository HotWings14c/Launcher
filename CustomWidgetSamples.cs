namespace Launcher;

/// <summary>The guide and example widgets EDASH puts in the Widgets folder.</summary>
static class CustomWidgetSamples
{
    public const string Guide = """
        # Making your own EDASH widget

        A widget is a folder in this Widgets folder with two files:

        ```
        Widgets\
          my-widget\
            widget.json   ← name, size and icon
            index.html    ← what it shows (HTML, CSS and JavaScript)
        ```

        Save a file and any copy of that widget on your boards reloads straight away,
        so you can keep EDASH open next to your editor while you work.
        New widgets show up in **Add widget** (right-click a board) under **Your widgets**.

        Tip: you can ask an AI assistant to "write an EDASH widget that shows …" and paste in this guide.

        ## widget.json

        ```json
        {
          "name": "My widget",
          "description": "One line shown in the widget gallery",
          "icon": "E8A1",
          "width": 3,
          "height": 2
        }
        ```

        - **icon**: a Segoe MDL2 Assets code (like `E8A1`) or any single character or emoji.
        - **width** and **height**: the starting size in board cells. People can resize it afterwards.
        - **entry** (optional): the page to show, if it isn't `index.html`.

        ## index.html

        A normal web page. It already has a see-through background and EDASH's font and colours,
        and it's resized to fit the widget. Use relative paths for your own images, scripts and styles.

        ### Colours

        These CSS variables follow whatever look is chosen in Customize:

        `--edash-accent`, `--edash-onAccent`, `--edash-text`, `--edash-subtext`, `--edash-surface`,
        `--edash-hover`, `--edash-line`, `--edash-danger`, `--edash-font`

        ```css
        .big { color: var(--edash-accent); font-size: 28px; }
        ```

        ### The `edash` object

        | Call | What it does |
        |---|---|
        | `edash.storage.get(key, fallback)` | Reads a value saved for this copy of the widget. |
        | `await edash.storage.set(key, value)` | Saves a value (as text). It's kept with the board and in backups. |
        | `await edash.storage.remove(key)` | Forgets a value. |
        | `await edash.fetch(url, { method, body, headers })` | Downloads from the web, even from sites that block pages (CORS). Returns `{ status, ok, text }`. |
        | `await edash.open(target)` | Opens a web address in the browser, or starts a program, file or folder. |
        | `await edash.ask(question, defaultText)` | Shows EDASH's text box. Returns what was typed, or `null` if cancelled. |
        | `edash.onTheme(fn)` | Calls `fn(theme)` when the look changes (the CSS variables update by themselves). |
        | `edash.theme` | The current colours, like `edash.theme.accent`. |
        | `edash.widget.instance` | An id for this copy of the widget, if you place it more than once. |

        Ordinary `fetch()`, `setInterval()`, `localStorage` and the rest of the web platform work too.

        ## Finding mistakes

        Right-click the widget's name on the board and choose **Developer tools** to see errors from your page,
        or **Reload**. If `widget.json` has a mistake, the widget says so instead of showing the page.

        ## Safety

        Widgets can start programs and reach the internet, like any program on your PC.
        Only add widget folders you wrote yourself or got from someone you trust.

        Delete a widget's folder to remove it. Delete `.examples-added` to get the example widgets back.
        """;

    public static readonly (string Folder, (string Name, string Text)[] Files)[] Examples =
    {
        ("countdown", new[]
        {
            ("widget.json", """
                {
                  "name": "Countdown",
                  "description": "Days, hours and minutes until a date you pick. An example to copy.",
                  "icon": "E916",
                  "width": 3,
                  "height": 2
                }
                """),
            ("index.html", """
                <!doctype html>
                <html>
                <head>
                  <meta charset="utf-8">
                  <style>
                    body { height: 100vh; display: flex; flex-direction: column; justify-content: center; padding: 0 14px; box-sizing: border-box; }
                    .label { color: var(--edash-subtext); font-size: 12px; }
                    .time { font-size: 30px; font-weight: 600; color: var(--edash-accent); margin: 2px 0 8px; }
                    button { align-self: flex-start; background: var(--edash-hover); color: var(--edash-text); border: 0;
                             border-radius: 8px; padding: 5px 12px; font: inherit; cursor: pointer; }
                    button:hover { background: var(--edash-accent); color: var(--edash-onAccent); }
                  </style>
                </head>
                <body>
                  <div class="label" id="label"></div>
                  <div class="time" id="time"></div>
                  <button id="change">Change</button>
                  <script>
                    function show() {
                      const name = edash.storage.get('name', 'New Year');
                      const when = new Date(edash.storage.get('date', (new Date().getFullYear() + 1) + '-01-01T00:00'));
                      let left = Math.max(0, when - new Date()) / 60000;
                      const days = Math.floor(left / 1440), hours = Math.floor(left % 1440 / 60), mins = Math.floor(left % 60);
                      document.getElementById('label').textContent = 'Until ' + name;
                      document.getElementById('time').textContent = days + 'd ' + hours + 'h ' + mins + 'm';
                    }
                    document.getElementById('change').onclick = async () => {
                      const name = await edash.ask('What are you counting down to?', edash.storage.get('name', 'New Year'));
                      if (name === null) return;
                      const date = await edash.ask('When? (like 2027-07-04 18:00)', edash.storage.get('date', '').replace('T', ' '));
                      if (date === null || isNaN(new Date(date.replace(' ', 'T')))) return;
                      await edash.storage.set('name', name);
                      await edash.storage.set('date', date.replace(' ', 'T'));
                      show();
                    };
                    show();
                    setInterval(show, 10000);
                  </script>
                </body>
                </html>
                """)
        }),
        ("crypto-price", new[]
        {
            ("widget.json", """
                {
                  "name": "Crypto price",
                  "description": "Live price of a coin from CoinGecko. Shows how to read a web API.",
                  "icon": "E8C7",
                  "width": 3,
                  "height": 1
                }
                """),
            ("index.html", """
                <!doctype html>
                <html>
                <head>
                  <meta charset="utf-8">
                  <style>
                    body { height: 100vh; display: flex; align-items: center; gap: 12px; padding: 0 14px; box-sizing: border-box; cursor: pointer; }
                    .coin { color: var(--edash-subtext); text-transform: capitalize; }
                    .price { font-size: 22px; font-weight: 600; }
                    .up { color: #23A55A; } .down { color: var(--edash-danger); }
                  </style>
                </head>
                <body title="Click to pick another coin">
                  <div><div class="coin" id="coin"></div><div class="price" id="price">…</div></div>
                  <div id="change"></div>
                  <script>
                    async function update() {
                      const coin = edash.storage.get('coin', 'bitcoin');
                      document.getElementById('coin').textContent = coin;
                      try {
                        const r = await edash.fetch('https://api.coingecko.com/api/v3/simple/price?ids=' + encodeURIComponent(coin) + '&vs_currencies=usd&include_24hr_change=true');
                        const data = JSON.parse(r.text)[coin];
                        if (!data) throw new Error('Unknown coin');
                        document.getElementById('price').textContent = '$' + data.usd.toLocaleString();
                        const change = data.usd_24h_change || 0;
                        const el = document.getElementById('change');
                        el.textContent = (change >= 0 ? '▲ ' : '▼ ') + Math.abs(change).toFixed(1) + '%';
                        el.className = change >= 0 ? 'up' : 'down';
                      } catch (e) {
                        document.getElementById('price').textContent = 'Not found';
                      }
                    }
                    document.body.onclick = async () => {
                      const coin = await edash.ask('Coin (as named on CoinGecko, like bitcoin or ethereum)', edash.storage.get('coin', 'bitcoin'));
                      if (coin) { await edash.storage.set('coin', coin.trim().toLowerCase()); update(); }
                    };
                    update();
                    setInterval(update, 120000);
                  </script>
                </body>
                </html>
                """)
        })
    };
}
