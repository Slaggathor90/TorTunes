# TorTunes visual identity

The whole look in one page, for any TorTunes app (Windows, Android, Mac). Everything you need is here; you don't need to read the Windows code. Values come from the Windows app (`src/TorTunes.App/App.xaml`, `src/TorTunes.Core/Library/CoverTint.cs`), which is the reference if they ever disagree.

The look in one sentence: **stock platform UI, plus the app icon's amber as the only accent, album covers tinting the player, and big bold page titles.**

## 1. Accent colour: amber

The accent is the amber of the app icon (`src/TorTunes.App/Assets/icon256.png`). Use it everywhere the platform would use its own accent or brand colour: primary buttons, sliders, progress, selection, toggles, links.

| Role | Dark theme | Light theme |
|---|---|---|
| Fills (buttons, bars, sliders, selection) | `#E8A838` | `#C07F10` (deeper, so it stands out on white) |
| Accent text and icons | `#E8A838` | `#7A4F00` (dark amber-brown, for readability) |
| Text and icons **on** an amber fill | `#1A1A1A` (near-black) | `#1A1A1A` (near-black) |

Full ramp, darkest to lightest: `#4A3000` · `#7A4F00` · `#C07F10` · `#D4951F` · `#E0A030` · `#E8A838` · `#F3C26B`

Rules:
- **Never white text on amber.** Always near-black `#1A1A1A`.
- **No orange accent.** It was tried and rejected. Orange (`#E2622B`) appears in one place only: the striped "to remove" warning segment in the storage bar (section 5).
- Everything else (backgrounds, surfaces, grey text, dividers) is the platform's own neutral dark/light theme. Don't add other brand colours.
- Follow the system dark/light setting.

## 2. Cover-art tint

The **player bar** (now playing), the **open album view** and the **big cover view** (the playing song filling the window: big cover left; title, artist, controls and the album's songs right) take a calm background colour from the current album cover. Everything else keeps the normal background.

How the colour is picked (from a 16×16 downscale of the cover):
1. Convert each pixel to HSL. Skip transparent pixels.
2. Weight each pixel by `saturation × max(0, 1 − |lightness − 0.5| × 1.8)`, so colourful mid-tones count and near-black, near-white and grey pixels barely count.
3. Put pixels in **12 hue buckets** (30° each). The bucket with the most weight wins. Average that bucket's RGB (weighted) and take its hue and saturation.
4. If the average weight per pixel is under **0.06**, the cover is basically grey: **no tint**, use the normal background.
5. Cap saturation at **0.45** so loud covers give a calm colour.

Only hue and saturation come from the cover. Lightness is fixed per theme, so text stays readable on any cover:

| | Dark theme | Light theme |
|---|---|---|
| Background | HSL lightness 0.15, then darken in 0.01 steps until WCAG relative luminance ≤ **0.03** | HSL lightness 0.92, then lighten in 0.01 steps until luminance ≥ **0.75** |
| Edge / divider line | HSL lightness 0.24 | HSL lightness 0.82 |

Compute it off the main thread, cache it per cover, and recompute the colours when the theme changes. On Android, `androidx.palette` is not a substitute: port the steps above so both apps pick the same colour for the same cover.

## 3. Typography

Platform system font (Windows: Segoe UI Variable; Android: the default sans, e.g. Roboto). Normal body sizes from the platform. Two custom styles:

| Style | Size | Weight | Letter spacing | Notes |
|---|---|---|---|---|
| Page title (Albums, Songs, Playlists…) | 40 | Bold | −0.02 em | One line, ellipsis if too long. Like a section sign in a record shop. |
| Album title (open album) | 26 | Bold | −0.01 em | |

Sizes are Windows effective pixels; on Android use the same numbers in sp, and scale the page title down on a narrow phone screen if 40sp is too much (keep it clearly bigger and bolder than the platform's standard title). Song and album names in lists and tiles are SemiBold, the rest regular.

## 4. Shapes

Two corner sizes only:
- **4** for album covers and other artwork (tiles, thumbnails, big cover), and small bars.
- **8** for cards, panels, bordered lists and the open album view.
- The play/pause button is a full circle (amber fill, near-black icon).

On Android use 4dp and 8dp. Don't use Material 3's larger default rounding (12–28dp) on these elements.

## 5. Storage bar (device sync view)

A stacked bar, 18 high, corner 4:

| Segment | Dark | Light |
|---|---|---|
| Synced (TorTunes files) | `#E8A838` | `#E8A838` |
| To add | `#F6DDA6` | `#F6DDA6` |
| To remove | diagonal stripes `#E2622B` / `#8A3518` (7px repeat, 55/45) | same |
| Other files | `#6B6B6B` | `#9A9A9A` |
| Free | white at 13% opacity (`#22FFFFFF`) | black at 13% opacity (`#22000000`) |

## 6. Android quick mapping (Material 3 / Compose)

Use a fixed colour scheme (not dynamic colour / Material You), with:

| Material role | Dark | Light |
|---|---|---|
| `primary` | `#E8A838` | `#C07F10` |
| `onPrimary` | `#1A1A1A` | `#1A1A1A` |
| `primaryContainer` | `#4A3000` | `#F3C26B` |
| `onPrimaryContainer` | `#F3C26B` | `#4A3000` |
| `secondary`, `tertiary` | same as `primary` (one accent only) | same as `primary` |

Use `#7A4F00` instead of `primary` for amber *text* in light theme (e.g. `TextButton` content, links), because `#C07F10` text on white is hard to read. Leave surfaces, backgrounds and outlines at Material's neutral defaults. Set shapes to `small = 4.dp`, `medium = 8.dp`.
