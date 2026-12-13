# Oxipital Live protocol (version 1)

`LiveServer` (package `com.gamgie.oxipital.live`) serves the open Unity scenes on one port (9020 by default), over
HTTP and WebSocket. The format is [OSCQuery](https://github.com/Vidvox/OSCQueryProposal)'s JSON, extended for a live
console (Golden Oxipital): values travel as JSON over the WebSocket instead of OSC packets, and there are commands
for groups, presets and a binary position stream. It runs next to the Unity-OSCQuery server used by Chataigne; both
read the same public fields, so Chataigne sessions keep working.

The server runs in Play mode only. A throwaway test page is served at `http://<machine>:9020/console` (in the Editor;
in a build, copy `Tools~/test-console.html` to `StreamingAssets/oxipital-live-console.html`), or open the file
directly in a browser.

## Addresses

Built like OSCQuery's: `/` + GameObject names + component short class name + member name, e.g.
`/Ballet/Orb_Groups/Orb_Group_1/OrbGroup/life`, the same addresses as Unity-OSCQuery (so as Chataigne's): spaces in
names become `_` and parentheses are dropped. The root is the `rootObject` of the scene's OSCQuery component (its
children are at `/`), or the LiveServer's own `rootObject`; without either, every root object of the scenes. Two
siblings with the same name get `_2`, `_3`... appended (Unity-OSCQuery keeps one of them).

- Public instance fields of MonoBehaviours, of types float, double, int, bool, enum, Vector2, Vector3, Vector4, Color,
  string, Gradient, AnimationCurve. Fields marked `[OSCQuery.DoNotExpose]` are left out (any attribute named
  `DoNotExpose` or `NonLive`), as are other types (object references, arrays).
- Public parameterless `void` methods of non-Unity components: triggers.
- `Transform` (per object): `position`, `rotation` (Euler degrees), `scale`, all local.
- A few properties of components whose settings are properties (Unity-OSCQuery exposes every property; Live only
  these): `Light` (`enabled`, `intensity`, `color`, `useColorTemperature`, `colorTemperature`, `range`, `spotAngle`,
  `innerSpotAngle`, `shadows`, `shadowStrength`, `bounceIntensity`), `SpoutSender` (`spoutName`, `keepAlpha`),
  `SpoutReceiver` (`sourceName`), `SyphonServer` (`serverName`, `keepAlpha`), `SyphonClient` (`serverName`,
  `appName`). The list is `builtInProperties` in `LiveTree.cs`; a property missing from the installed version is skipped.
- Objects holding a `Dancer` (or subclass) are left out with their children: there are hundreds, and they are in the
  position stream instead (configurable on the LiveServer).

The structure is checked 4 times per second (every frame while a preset waits for groups to appear). A rename alone
is noticed at the next structure change (reading names allocates).

## HTTP

- `GET /` or `GET /<address>`: the node in OSCQuery JSON, values included.
- `GET /?HOST_INFO`: `{"NAME": "Oxipital Live", "OXI_PROTOCOL": 1, "OXI_STREAM_STRIDE": 40, "EXTENSIONS": {...}}`.
- CORS is open (`Access-Control-Allow-Origin: *`).

A node: `FULL_PATH`, and `CONTENTS` for a container or, for a parameter:

| Key | Content |
|---|---|
| `TYPE` | OSC type tag: `f`, `i` (int, enum), `T` (bool), `ff` / `fff` / `ffff` (vectors, color), `s` (string, gradient, curve), `N` (trigger) |
| `OXI_KIND` | `float`, `int`, `bool`, `enum`, `vector2`, `vector3`, `vector4`, `color`, `string`, `gradient`, `curve`, `trigger`; containers of a component have `"OXI_KIND": "component"`; a float field marked `[WholeNumber]` (`count`) is reported as `int` (`TYPE` `i`) and written rounded |
| `ACCESS` | 1 read-only, 2 trigger, 3 read-write |
| `VALUE` | `[value]` (one element, in the JSON value form below) |
| `RANGE` | `[{"MIN": 0, "MAX": 1}]` from `[Range]` (one per component); enums `[{"VALS": [0, 1, ...]}]` |
| `OXI_ENUM` | `[["UnlitOpaque", 0], ["UnlitAdditive", 1], ...]` |
| `DESCRIPTION` | the `[Tooltip]` |
| `OXI_HEADER` | the last `[Header]` above the field in its class (Unity Inspector sections); fields come base class first, in declaration order |
| `OXI_OPTIONS` | name of the list of allowed strings of a string field, sent apart in `LISTS`: `balletNames` for a `[BalletName]` field (`targetMasterBallet`), `ndiSources` for an `[NdiSourceName]` field (`VideoInput.ndiName`) |

## Values

| Kind | JSON |
|---|---|
| float, int, bool, enum | a number (bool 0 / 1, enum its integer value) |
| vector2/3/4 | `[x, y(, z(, w))]` |
| color | `[r, g, b, a]`, linear, HDR (above 1) allowed |
| string | a string |
| gradient | `{"mode": 0, "colors": [[t, r, g, b], ...], "alphas": [[t, a], ...]}` |
| curve | `{"keys": [[time, value, inTangent, outTangent], ...], "pre": wrapMode, "post": wrapMode}`; a weighted key adds `inWeight, outWeight, weightedMode` (Unity's `WeightedMode`: 1 In, 2 Out, 3 Both); an infinite tangent (stepped key) is the string `"Infinity"` or `"-Infinity"` |

Numbers have at most 6 decimals.

## WebSocket

Connect to `ws://<machine>:9020`. Every text message is `{"COMMAND": "...", "DATA": ...}`.

### Client to Unity

| COMMAND | DATA | Effect |
|---|---|---|
| `LISTEN` | address (`"/"` = everything) | receive `VALUES` for that branch (OSCQuery's LISTEN, by branch) |
| `IGNORE` | address | stop a `LISTEN` |
| `GET` | address | answered by `TREE` with the node |
| `HOST_INFO` | | answered by `HOST_INFO` |
| `SET` | `{"/address": value, ...}` | sets values (a trigger address calls it) |
| `CALL` | address | calls a trigger |
| `ADD` / `REMOVE` | a manager's address, e.g. `"/Ballet/Orb_Groups"` | count + 1 / − 1 (the manager adds or removes its last group). `ADD` also takes `{"path": manager, "set": {"Component/field": value}}`: the values are set on the new group (relative to it) before its `PATH_ADDED` is sent, e.g. `{"path": "/Ballet/Force_Groups", "set": {"StandardForceGroup/forceType": 1}}` adds a radial force. Pending for 5 s. |
| `PRESET_LIST` | | answered by `PRESET_LIST` |
| `PRESET_SAVE` | `{"name": "...", "scope": "/", "snapshot": bool}` | saves; answered by `PRESET_SAVED`, every client gets `PRESET_LIST`. A name with `/` goes in a sub-folder (`"Act 1/Intro"`). `snapshot` (default: only when the preset has no thumbnail yet) takes its thumbnail |
| `PRESET_LOAD` | `{"name", "time": 2, "scope", "switchAt": 0.5, "ease": "smooth" \| "linear"}` | starts a transition; answered by `PRESET_LOADING` |
| `PRESET_SNAPSHOT` | `{"name"}` | thumbnail of the preset: a JPEG of the camera's image (Oxipital Camera's output, else the main camera's target, else the screen) at the end of the frame, `thumbnailWidth` (192) pixels wide, saved as `<name>.jpg` next to the preset; every client then gets `PRESET_LIST` |
| `PRESET_THUMBNAIL` | `{"name"}` | answered by `PRESET_THUMBNAIL` `{"name", "stamp", "jpeg": base64}` |
| `PRESET_FOLDER` | `{"name": "Act 1"}` | creates a folder; every client gets `PRESET_LIST` |
| `PRESET_MOVE` | `{"name", "to"}` | moves or renames a preset and its thumbnail (`"to": "Act 1/Intro"`); every client gets `PRESET_LIST` |
| `PRESET_DELETE` | `{"name"}` | deletes the file and its thumbnail, or an empty folder (`"Act 1/"`); every client gets `PRESET_LIST` |
| `STREAM` | rate in Hz (0 = off) | binary position stream; answered by `STREAM_LAYOUT` |
| `PREVIEW` | `{"rate": Hz (0 = off, at most 30), "width": px (64 to 1920, default 480)}` or a rate | binary camera preview (below) |

### Unity to client

| COMMAND | DATA |
|---|---|
| `VALUES` | `{"/address": value, ...}`: every listened value that changed since the last frame, whoever changed it (console, Chataigne, Timeline, scripts). Not echoed to the client that set it. Gradients and curves are checked once per second. |
| `PATH_ADDED` / `PATH_REMOVED` | address: the highest node of a branch that appeared / disappeared (OSCQuery). `GET` it for its content. Sent to every client. |
| `TREE`, `HOST_INFO`, `PRESET_LIST` (`[{"name", "folder": true}, ..., {"name", "scope", "saved", "thumbnail": stamp}]`: folders first, then presets; `thumbnail` only when there is one, its stamp changes with it), `PRESET_SAVED` (`{"name", "values"}`), `PRESET_LOADING` (`{"name", "values"}`), `STREAM_LAYOUT` | answers |
| `LISTS` | `{"balletNames": ["None", "Orb Group 1", ...], "ndiSources": ["MACHINE (MapGyver)", ...]}`: the lists named by `OXI_OPTIONS`. `balletNames` = None + every dancer group of Oxipital Core's `DancerGroups.All`, sent on `LISTEN` and to every client when it changes (on structure changes); `ndiSources` = the NDI sources KlakNDI's `NdiFinder` sees, looked up every 2 s while a client listens and the scene has an NDI field. |
| `ERROR` | message |

## Presets

JSON files in `StreamingAssets/presets` (configurable; relative to StreamingAssets or absolute), one per preset,
named after it. They hold no machine path and travel with the project.

```json
{
  "format": "oxipital-preset",
  "version": 1,
  "name": "Act 2 storm",
  "scope": "/",
  "saved": "2026-12-12T14:35:46Z",
  "values": {
    "/Ballet/Orb_Groups/OrbManager/count": 2,
    "/Ballet/Orb_Groups/Orb_Group_1/OrbGroup/life": 10,
    ...
  }
}
```

- **Scope** `/` = a scene preset, limited to the LiveServer's preset roots (`/Ballet`, `/Cameras` by default: forces,
  orbs, lights, camera). Another scope (e.g. `/Ballet/Orb_Groups/Orb_Group_2`) = a group preset; its paths are
  stored relative to the scope (`/OrbGroup/life`), so loading it with another `scope` applies it to another group.
- Not captured: triggers, read-only fields, Transforms (option), and the components listed in
  `presetExcludeComponents` (LiveServer, Spout output, screenshot, optical flow input, `CameraProjection`: the
  projection mode belongs to the venue, not to the preset).
- **Transition**: numeric values are interpolated over `time` (smoothstep, or linear); bool, enum, string, gradient
  and curve switch at once at `switchAt` (0 = start, 1 = end). Group counts are values like the others: a manager's
  count ramps, its new groups take their preset values as soon as they exist (they fade in with the usual count fade).
  A value set during the transition (console, MIDI) leaves the transition. Loading another preset starts from where
  the values are.
- From Chataigne or a Timeline signal: `LiveServer.presetName`, `presetTime`, then `LoadPreset()` / `SavePreset()`.

## Binary position stream

After `STREAM`, Unity sends binary messages at the asked rate. `STREAM_LAYOUT` (again after every structure change)
gives `{"stride": 40, "header": 16, "groups": ["/Ballet/Orb_Groups/Orb_Group_1", ...]}`.

Little-endian. Header (16 bytes): `"OXPS"`, uint32 sequence, uint32 item count, float32 `Time.time`. Then per item
(40 bytes): uint16 group (index in `groups`; `0xFFFF` = the main camera), uint16 index in the group, float32 position
x y z (world), float32 rotation x y z w, float32 scale (lossy x; the camera's vertical field of view), float32 intensity
(dancer `weight` x `intensity`; 1 for the camera).

## Camera preview

After `PREVIEW`, Unity sends binary messages: `"OXPV"`, uint32 sequence, uint16 width, uint16 height (little-endian),
then a JPEG of the camera's image (Oxipital Camera's `CameraSpoutManager` output, the projection mode's included, else
the main camera's target texture). It is the previous frame's image, halved step by step on the GPU, read back
asynchronously and encoded on a worker thread; a new capture starts only when the last one is done. One capture serves
every client that asked, at the fastest rate and largest width asked. `LiveServer.previewFlip` turns it upside down if
the graphics API reads rows the other way.

## Cost

Per frame, with clients listening: one compiled getter per exposed numeric value and a float compare, no allocation
(measured outside Unity: about 2 bytes per frame on average, from the gradient check once per second). Nothing is
read when no client listens. Incoming messages are parsed on the main thread (they allocate, at the rate the console
sends them). Sockets run on background threads.
