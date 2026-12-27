namespace Shone.Html5;

// Portals and secondary windows have their own style ancestors. Each applies the
// same defaults and the owning viewer's inline theme variables on its own root.
internal static class BrowserStyles
{
    internal const string Controls = """
        @layer shone-browser {
          .shone-browser-ui {
            --browser-edge: var(--html5-border, var(--aw-border, light-dark(#cbd2dc, #505967)));
            --browser-accent: var(--html5-accent, var(--aw-accent, light-dark(#165ca1, #86c6ff)));
            --browser-radius: var(--html5-radius, var(--aw-radius, 6px));
            color: var(--html5-chrome-text, var(--aw-text, CanvasText));
            background-color: var(--html5-chrome, var(--aw-bg, light-dark(#f3f5f8, #20242b)));
          }
          .shone-browser-ui button, .shone-browser-ui input {
            color: var(--html5-control-text, var(--aw-text, CanvasText));
            background-color: var(--html5-control, var(--aw-control, light-dark(#ffffff, #303640)));
            border-color: var(--browser-edge);
            border-radius: var(--browser-radius);
          }
          .shone-browser-ui button:hover {
            background-color: var(--html5-hover, var(--aw-control-hover, light-dark(#e8eff8, #414b59)));
          }
          .shone-browser-ui button:active {
            background-color: var(--html5-pressed, var(--aw-control-pressed, light-dark(#d8e5f4, #252b35)));
          }
          .shone-browser-ui input {
            color: var(--html5-field-text, FieldText);
            background-color: var(--html5-field, Field);
          }
          .shone-browser-ui button:focus-visible, .shone-browser-ui input:focus {
            outline: 2px solid var(--browser-accent);
          }
          .shone-browser-ui .shone-browser-primary, .shone-browser-ui button.shone-browser-primary {
            color: var(--html5-accent-text, var(--aw-accent-text, light-dark(white, #102033)));
            background-color: var(--browser-accent);
            border-color: var(--browser-accent);
          }
          .shone-browser-dialog {
            color: var(--html5-surface-text, var(--aw-text, CanvasText));
            background-color: var(--html5-surface, var(--aw-surface, Canvas));
          }
          .shone-browser-ui .shone-browser-muted { color: var(--html5-muted, var(--aw-text-muted, GrayText)); }
          .shone-browser-ui .shone-browser-link { color: var(--browser-accent); }
          .shone-browser-ui .shone-browser-error { color: var(--html5-error, var(--aw-danger, light-dark(#b42818, #ffaba1))); }
          .shone-browser-ui .shone-browser-swatch { border: 1px solid var(--browser-edge); }
          @media (forced-colors: active) {
            .shone-browser-ui { color: CanvasText; background-color: Canvas; --browser-edge: ButtonBorder; }
            .shone-browser-ui button { color: ButtonText; background-color: ButtonFace; }
            .shone-browser-ui button:hover, .shone-browser-ui .shone-browser-primary,
            .shone-browser-ui button.shone-browser-primary { color: HighlightText; background-color: Highlight; }
          }
        }
        """;

    internal const string Shell = """
        @layer shone-browser {
          .shone-browser-toolbar {
            position: relative; z-index: 10; display: flex; flex-direction: row;
            align-items: center; flex-wrap: wrap; flex-shrink: 0;
            gap: var(--html5-gap, 6px); padding: var(--html5-padding, 6px);
            border-bottom: 1px solid var(--browser-edge);
          }
          .shone-browser-address {
            flex: 1; min-width: 280px; display: flex; align-items: center; gap: var(--html5-gap, 6px);
          }
          .shone-browser-status {
            flex-shrink: 0; width: 100%; min-height: 24px; padding: 3px 8px;
            font-size: var(--html5-status-size, 12px); white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
            border-top: 1px solid var(--browser-edge);
          }
          .shone-browser-menu {
            position: fixed; left: 0; top: 0; width: 260px; max-width: 100vw; max-height: 240px; overflow: auto;
            display: flex; flex-direction: column; gap: 4px; padding: var(--html5-padding, 6px);
            border: 1px solid var(--browser-edge); border-radius: var(--browser-radius);
          }
        }
        """;
}
