# Design

The map is the app. Everything else floats over it, says one thing well and gets out of the way.

## One app, three natives

The three versions share what they say and how they behave, not how they are drawn. Each is made of its own
platform's controls, so it changes with the platform.

| | iPhone and iPad | Android | Web |
| --- | --- | --- | --- |
| Follows | [Human Interface Guidelines](https://developer.apple.com/design/human-interface-guidelines), [Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/liquid-glass) | [Material 3 Expressive](https://m3.material.io/) | Shoreline |
| Drawn by | SwiftUI | Jetpack Compose | HTML and CSS |
| Color | The system's, with one tint | The wallpaper's (dynamic color), or a scheme from the teal `#00705A` | Shoreline's tokens |
| Search | A capsule at the bottom, where the thumb is | A search bar at the top | A pill at the top left |
| A flight | System sheet with two heights, glass behind it | Standard bottom sheet with two heights, no scrim | An island beside the map, a sheet when narrow |
| Choices | Segmented pickers, toggles | Connected button groups, switches | Segments |
| Type | San Francisco | Roboto, the device's own | Fira Sans, JetBrains Mono for numbers, Rajdhani for titles |
| Before iOS 26 | System material in place of glass | | |

- **The map stays live** beside a small sheet. Nothing dims it, and a selected aircraft sits in the middle of
  what is left uncovered. It stays there while people zoom or turn the map, until they drag it away or close the flight.
- **Search is always in reach.** Where an open flight covers its bar, a button takes its place.
- **Back closes what is open**, on the web as well, and only then leaves.
- **Motion is the platform's own.** Springs from the motion scheme on Android, system transitions on iOS.
  The web version stands still for people who ask for less motion.
- **Glass is for controls that float over the map**, never for content, and never on top of more glass.

## The map

- It has its own light and dark, chosen apart from the app's: many people want a dark map all day.
- Aircraft are colored by altitude, with a halo so that they read over labels. Somebody who turns that off gets them
  white on the dark map and ink on the light one. The silhouette says what kind, and for what flies most
  which: a 787 has other wings than a 777, and a CRJ has its engines at the back. They are drawn from real measurements
  in `tools/map/shapes.mjs`. A larger aircraft is larger on the map, but by less than in truth, or a Cessna would be a dot.
- One accent, mint `#61FFD5` on dark and teal `#00705A` on light: the selected aircraft, its trail and its
  label.
- Aircraft glide between updates. After 45 seconds without news one holds still, then fades, then goes: old data
  has to look old.
- An aircraft that nobody has reported for a while is where the server thinks it is, and is drawn fainter. Its sheet
  says "Estimated" and when it was last heard from. When a report comes, it flies over to where it really is.
- The way behind is one line from the airport to the aircraft: strong where somebody saw it, and faint where nobody did,
  mostly over oceans. The way ahead is dashed. Faint and dashed are how earlier flights between the two airports went,
  where too few were seen the air corridors that other flights take, or else the shortest way. The sheet says which, because neither is what this flight has filed. When
  nobody knows where a flight came from, its line fades in, so that it doesn't look as if it had begun in the sky.
- The sheet of a flight has its climb and descent as a curve, in the same colors. What nobody has seen yet, or at all, is
  dashed: up to the filed altitude, level, and down at three degrees.
- Air corridors are a layer to switch on: quiet blue lines under everything that flies, wider and stronger where more do,
  and with their direction from close up. They belong to the map. Nothing about them can be tapped.
- A whole route fits on a phone, from Tokyo to London, between the search bar and the sheet.
- The map turns with two fingers. A compass appears once it isn't facing north, and a tap faces it north again.

## Words

- Sentence case. No emoji, no exclamation marks. American spelling.
- Say what is known, and how well. A route that only might be right says so; a landing time that is arithmetic
  isn't called an estimate from the airline.
- An empty value is left out, not shown as a dash.
- A problem says what happened and what to do, in the words of somebody looking at a map: "Live data
  is used up for today", not "HTTP 503".

## The mark

An aircraft leaving the water, in lit dots on a 23 × 23 flip-dot board: Shoreline's night board `#0D0D0D`, unlit
dots `#191919`, the aircraft from `#66A6D9` at the tail to `#F2F6F2` at the nose, the water in `#80B8AE`,
`#468287` and `#28586A`. `tools/map/build-icon.mjs` draws all of it: the layers for Icon Composer, Android's
adaptive and themed icons, the splash screen and the web's icons come from that one grid.

The flip-dot board appears in the icon, on the welcome screen and as the route of a flight, on every platform. It is
the one loud thing, so it is nowhere else.

## Accessibility

- Every control has a name and is at least 44 pt (48 dp on Android). A sheet's grabber can be worked without
  dragging.
- Text follows the system's size. Rows wrap before they cut anything off.
- Color is never the only sign: an emergency has words, a late flight has the word.
