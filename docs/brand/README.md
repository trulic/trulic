# Trulic brand

The mark and the palette for everything that carries the Trulic name: the generated documentation, a report, the editor extension, and a website.

## The mark

<img src="../../logo.svg" alt="The Trulic mark" width="96">

A gate: a purple lintel that rests on two green pillars, as a claim rests on its evidence.

| File | Use |
| ---- | --- |
| [`logo.svg`](../../logo.svg) | A light background. |
| [`logo-dark.svg`](logo-dark.svg) | A dark background. |
| [`logo-mono.svg`](logo-mono.svg) | One colour. Inline it and it takes the colour of the text; as an image it is black. |
| [`logo.png`](../../logo.png) | A 512 px raster of `logo.svg`, for a format that cannot hold SVG. |

- Keep clear space of one pillar width on each side.
- Do not show the mark smaller than 16 px.
- Use only these colourings. Do not put the light version on a dark background.

## The palette

Each hue has one job. Do not use a hue for a second meaning.

| Hue | Job |
| --- | --- |
| Purple | Structure: the lintel of the mark, keywords, links, and the active state. |
| Green | Truth: the pillars of the mark, and evidence that held. |
| Ink | Text, surfaces, and borders. A grey with a purple tint. |
| Teal | Types and capabilities in code. |
| Sky | Sampled evidence, which is not proof. |
| Amber | Trust: a refused claim and an extern. |
| Orange | A claim that ran and was not established. |
| Rose | Rejection: a failed claim, an error, and an unmet obligation. |

Each hue is a ramp of eleven steps, 50 to 950. [`tokens.css`](tokens.css) holds every step as a custom property, such as `--trulic-purple-700`. The steps most used:

| Hue | 50 | 200 | 400 | 500 | 700 | 950 |
| --- | -- | --- | --- | --- | --- | --- |
| Purple | `#F8F5FE` | `#E4D3FF` | `#C08FFE` | `#AB63F9` | `#7223B5` | `#2B074A` |
| Green | `#EEFAF3` | `#B9EACE` | `#4DC58D` | `#07A76E` | `#006E47` | `#002716` |
| Ink | `#FAFAFD` | `#E6E5EE` | `#A5A2B1` | `#7B7889` | `#433F53` | `#100D1B` |
| Teal | `#EEF9FA` | `#BAE6E8` | `#52BEC3` | `#0AA3A9` | `#01696E` | `#002527` |
| Sky | `#F0F8FF` | `#BDE2FE` | `#5DB4F1` | `#2298DF` | `#026295` | `#002238` |
| Amber | `#FCF6EB` | `#F0DAAF` | `#D2A339` | `#B58700` | `#765601` | `#2A1D00` |
| Orange | `#FEF5F0` | `#FED2B9` | `#F48C4D` | `#DE6904` | `#924200` | `#371300` |
| Rose | `#FFF4F5` | `#FFCED3` | `#FE7B90` | `#F3436C` | `#AC003F` | `#420012` |

The two brand colours are purple 700 (`#7223B5`) and green 500 (`#07A76E`).

| | Light | Dark |
| --- | --- | --- |
| Page | white | ink 950 |
| Panel | ink 50 | ink 900 |
| Text | ink 900 | ink 100 |
| Muted text | ink 600 | ink 400 |
| Border | ink 200 | ink 800 |
| Link | purple 700 | purple 300 |
| Text in a hue | step 700 | step 300 |
| Tint behind that text | step 50 | step 950 |
| Border of that tint | step 200 | step 800 |
| Solid fill | step 700, white text | step 400, ink 950 text |
| Dot or icon | step 500 | step 400 |
| The mark | purple 700, green 500 | purple 400, green 400 |

Each text pair above has a contrast ratio of 5.9:1 or more. Green 500 has 3.1:1 on white, so it is for the mark, a dot, or an icon, never for text.

## Claim results

A claim result is a badge. The weight of its fill follows the strength of its evidence, so a sampled claim never looks like a proven one. A badge always carries its label: colour is never the only signal.

| Result | Hue | Fill |
| ------ | --- | ---- |
| proven | Green | Solid |
| verified | Green | Tint |
| sampled | Sky | Tint |
| refused | Amber | Tint |
| unverified | Orange | Tint |
| failed | Rose | Solid |
| not run | Ink | Dashed outline |
| no result, no claims | Ink | Tint |
| skipped | Ink | None |

A trust entry takes the hue of what it rests on: amber for an extern reached, a refused claim and an unresolved mutation comparison, sky for a sampled claim, teal for a contextual default.

The editor shows a live verification state as a dot at step 500, which holds on a light and a dark theme: green for verified, sky for sampled, rose for failed, orange for unverified, amber for refused, purple for running, and ink 400 for unknown.
