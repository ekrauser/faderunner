---
title: faderunner enclosure
type: field-guide
status: draft
---

# faderunner enclosure

A 3D-printed wedge case with two flat plates on top: a shallow **fader plate**
and, behind and above it, a steeper **display plate** with a printed bezel
through it. The controller board ([pcb.md](pcb.md)) lies on the case floor
against the rear wall. Size: **222.6 mm wide, 246.3 mm deep, 30.0 mm high at the
front and 115.2 mm at the back**, channel pitch 38 mm.

![Front three-quarter view](img/enclosure/buttons-above-front.png)

The black blocks in the renders stand in for the fader caps, which are not
designed yet.

Every dimension is in `enclosure/params.py`, with its source and a status:
`measured`, `owner`, `choice`, `board`, `datasheet`, `estimate` or
`unverified`. The whole design regenerates from that file:
`cd enclosure && uv run python build.py` (`enclosure/README.md`). The build
fails if anything collides, a clearance falls short, a fader-plate support is
out of plane, or a part does not fit the P1S or the K40. It writes
`enclosure/out/report.md`, which has every computed size, gap and clearance and
the list of dimensions that are still unverified. Numbers the build computes
are quoted here only where a decision rests on them.

## Where it stands

2026-12-22:

- **The case is printed,** its inserts are set and the board is in it. The
  board did not go in as drawn: the two centre ribs were cut away first
  ("[What is left](#what-is-left)").
- **A fader fits the printed channel strip,** on its two M3 holes 120 mm apart,
  with M3 × 6 countersunk screws.
- **The fader plate has to be printed again.** The one that is printed has
  16 mm button holes, drawn before a button was measured. The button's thread
  is 11.6 mm across, and the hole is now 12.0 mm (`btn_hole_d`). Nothing else
  on the plate moved, so the new one fits the case that is printed.
- **The five display modules are in the printed bezel.**
- **Not cut:** the wooden plates. The K40's bed and kerf are not measured.
- **Not designed:** the fader caps.

## What it is

| Part | Made by | File |
|---|---|---|
| Case: floor, walls, ledges, ribs, cross ribs, the bend lip, board standoffs, rear-wall openings, cable-tie anchors, foot recesses | P1S, one piece | `enclosure/out/case.stl`, `.step` |
| Display bezel: one wide bezel with five windows, the module mounts on its back | P1S | `enclosure/out/display-bezel.stl`, `.step` |
| Fader plate, two pieces, wood: five slots, fader screw holes, five button holes, labels 1 to 4 and M, scale ticks | K40, 3 mm | `enclosure/out/laser/fader-plate-A.svg`, `-B.svg`, `.dxf` |
| Display plate, two pieces, wood: one opening for the bezel | K40, 3 mm | `enclosure/out/laser/display-plate-A.svg`, `-B.svg`, `.dxf` |
| Coupons: fader slot, button hole, kerf comb | K40, scrap | `enclosure/out/laser/coupon-*.svg`, `.dxf` |
| Printed test plates: each plate in one piece, a one-channel strip, a bezel test piece, bench legs | P1S | `enclosure/out/printed-plates/*.stl`, `.step` |
| Assembly with the board model (made by the build, not committed) | | `enclosure/out/assembly.step` |
| Build report | | `enclosure/out/report.md` |

### How the parts fit

- **Plates drop into recesses.** Each plate sits in a pocket in the top of
  the case. A raised printed lip surrounds it and hides its cut edges, and the
  plate's top is flush with the lip. The pocket is `plate_fit` (0.3 mm) larger
  than the plate on every side. The plate rests on a 7 mm ledge, which is the
  floor of the pocket. The ribs, cross ribs and the bend lip come up to the
  same plane.
- **Held by screws.** M3 pan-head screws go through the plates into heat-set
  inserts in the ledges, the bend lip, the rib posts, the cross-rib bosses and
  the cap at the back: 24 in the fader plate and 10 in the display plate. 3 mm
  ply bows, and screws pull it flat along every edge and in the middle.
- **The bend.** One printed beam runs the width of the case under the bend.
  The rear edge of the fader plate and the front edge of the display plate
  both rest on it, with a 6 mm printed strip between them on the top surface.
- **Behind the display plate** a flat cap runs back to the rear wall, over the
  modules that reach further back than the plate's top edge.
- **Ribs** between the faders stiffen the fader plate: 3 mm thick and 10 mm
  deep, with a 45° keel. Posts from the floor carry them where no board or plug
  is underneath. Each rib has cable-tie slots.
- **Board:** four standoffs with M3 inserts put the board 6 mm above the
  floor. Two pads support its rear edge on either side of the USB socket, so
  plugging in does not flex the board. USB-C, the barrel jack and the four
  status LEDs show through the rear wall, each labelled. Nothing on the panels
  touches the board: everything reaches it by cable.
- **Displays:** a printed bezel goes through one opening in the display plate
  from behind, and each module is screwed to the bezel's back ("[Display plate
  and bezel](#display-plate-and-bezel)").
- **Mute buttons** are above their faders, between fader and display, so a
  channel reads as one column: display, mute, fader. Their bodies hang over the
  board's front half, close to the switch headers.
- **Master on the right.**

![Section through the centre channel](img/enclosure/section-channel-3.png)

![Rear wall](img/enclosure/rear-wall.png)

![From above; the plate seams are in dark red](img/enclosure/buttons-above-top.png)

## Front edge

A 10 mm front wall with an 8 mm rounded top edge where the wrists rest, 10 mm
rounded vertical corners, and a front face raked back 6.2 mm at the floor
(15.8° from vertical) so the body seems to float above the desk. Every bottom
edge has a 1 mm chamfer. None of it needs support.

| Front | Three-quarter | Section through channel 3 |
|---|---|---|
| ![](img/enclosure/stepback-raked-front.png) | ![](img/enclosure/stepback-raked-three-quarter.png) | ![](img/enclosure/stepback-raked-section.png) |

- **Footprint on the floor:** 220.6 × 238.1 mm. The feet are 14 mm in from its
  edge.
- **It cannot be tipped by a push on a fader.** A push on a lever tip at the
  front end of its travel meets the desk 26.1 mm behind the front feet along
  the plate's normal, and 20.5 mm behind them straight down. `check.py` fails
  the build if either margin goes negative.
- **Depth:** 246.3 mm leaves 3.7 mm to the 250 mm limit for printing the case in
  one piece.

## Plate angles

- **Fader plate, 8°** (`fader_angle`). Desktop control surfaces with published
  drawings sit between 6° and 10°, and ergonomics standards put hand-operated
  surfaces at 0 to 15°.
- **Display plate, 60°** (`display_angle`). For a seated user whose eyes are
  400 to 500 mm above the desk and 500 to 600 mm back, a face square to the
  line of sight is at 59 to 69°.
- **The cost of 60° is height at the back.** A shallower display plate is
  lower and deeper: at 55° the case is already 250.6 mm deep, past the limit
  for printing it in one piece.

## The fader

The Behringer MF100T is Soundwell's SM10001: the maker's name is stamped on the
faders in hand, and Soundwell's drawing of it agrees with them on the hole
pitch and the thread. Depths not on that drawing were scaled from photos and
are *unverified*.

| Feature | Value, mm | From | Parameter |
|---|---|---|---|
| Mounting holes: two M3, in the top face | 120 apart | Measured: a fader fits the printed channel strip (2026-12-22) | `fader_screw_pitch` |
| Overall length, the motor's bracket included | 146.5: 72.5 from the middle of the travel to the motor end, 74 to the connector end | Soundwell's drawing | `fader_body_len` |
| Middle of the travel, from the middle of the length | 0.75 towards the motor end | Soundwell's drawing | `fader_hole_offset` |
| Motor end: length of the deep zone | 44 | Soundwell's drawing | `fader_motor_zone_len` |
| Motor end: motor body below the top face | 21 | Photo, *unverified* | `fader_motor_depth` |
| Motor end: the black board its two pins stand on | 26 below the top face | Soundwell's drawing | `fader_motor_pin_depth` |
| Connector end, housing off and pins cut down | About 12 below the top face; drawn as 13 | Owner's photo, *unverified* | `fader_conn_pin_depth` |
| Middle of the body, below the top face | 7 | Photo, *unverified* | `fader_mid_depth` |
| Frame width; across the ground tabs | 16.6; 18 | Photo and a listing, *unverified* | `fader_body_w`, `fader_conn_w` |
| Lever above the frame's top face | 7.2 | Photo, *unverified* | `lever_above_frame` |
| Lever: stem along the travel; T-bar on top of it | About 8; about 18 | Owner's photo, *unverified* | `lever_along` |

- **The motor is at the rear, by the button, and the pin end is at the front**
  (`fader_pins_end = "front"`; owner, 2026-12-22).
- **The pins are cut.** The connector housing is off and the four pins at the
  front are cut down. The motor's two pins are cut down to the black board they
  stand on: uncut they reach 29.5 mm below the top face and meet the display
  plugs on the controller board. Wires are soldered to the stubs; there is no
  plug on the fader.
- **The screws are M3 × 6 countersunk.** At each end of its travel the lever's
  T-bar reaches over a fader screw, so the heads have to sit flush. The printed
  plates have the countersink (`fader_csk_d`, 6.6 mm); a wooden plate is
  countersunk by hand.
- **The slot is centred on the two holes,** with 1.5 mm of slot beyond the
  lever at each stop (`slot_extra`).
- **Room in the case:** 1.25 mm between the front ledge and the pin end, and
  1.25 mm between the motor end and the cross rib (`front_margin`, `xrib_gap`).
- **Lever exposure.** By the photo estimate the lever stands 4.2 mm above a
  3 mm plate. Under about 4 mm a cap has too little to grip.

## Front height

The printed case is 30.0 mm high at the front (`front_h`). `build.py` can also
solve the height: everything that hangs from the plates rises with it, and it
finds the lowest at which every vertical gap holds. With the faders as they are
now it comes to the same 30.0 mm, set by fader 3's body over the J102 display
plug.

- **In the printed case the faders clear the display plugs by 1.0 mm and the
  fuse F2 by 1.8 mm** (`fader_below_clear` is 1.0). That is with the motor pins
  cut down; the gaps are listed in the report.
- **The mute button** is 22 mm from the bezel's underside to the end of its
  attached wires (measured 2026-12-15, approximate), so 19 mm below a 3 mm
  plate. It could be 12 mm longer before it set the height.
- Straight board headers would add about 15 mm to the front.

## Board headers and plugs

The case is drawn for right-angle pin headers on the board, which save vertical
space. They use the same holes as straight ones.

**Right-angle plug, as modelled** (all *unverified* estimates): pins about
2.5 mm above the board (`ra_pin_h`), the DuPont housing lying flat with its
top 6 mm above the board (`ra_plug_top`) and 14 mm long (`ra_plug_len`),
starting 3 mm from the hole row (`ra_offset`). Beyond the housing, 8 mm is
kept clear at the housing's height for the wire to bend in the board's plane
(`ra_wire_room`).

| Headers | Board x or row | Plug points | Why |
|---|---|---|---|
| Motor and button LED, J105..J505, J104..J504 | x 53.5, 3.5 mm in from the left edge | left, outward | Off the board's edge, away from the signal headers |
| Fader, J101..J501 | x 146, 4 mm in from the right edge | right, outward | Off the board's edge |
| Display, J102..J502 | 4 mm in from the front edge | forward | Off the board's front edge |
| Switch, J103..J503 | 9 mm behind the display row | rearward | Forward is blocked by the display headers 5.8 mm ahead |
| Debug, J3 | 16 mm behind the switch row | **not fitted** | See below |

Each plug and its wire room is a solid in the interference check, against
every other plug, the standoffs, the tall parts (C14, F1, F2, J2), the walls,
the ribs and cross ribs. None collides.

**J3, the debug header, is not fitted** (`j3 = "unfitted"`). The rearward switch
plugs J103 and J203 run over J3's holes, a J3 plug pointing forward would run
into the switch headers, and one pointing rearward would cover the RESET and
BOOT switches. Programming is over USB, so J3 is not needed. For a debugging
session, solder it in and leave switch plugs 1 and 2 off.

**Part:** Sullins PRPC040SBAN-M71RC, right-angle breakaway, 1 × 40, 2.54 mm
(DigiKey S1111EC-40-ND). The channel headers take 80 pins, exactly two strips;
three allow for breakage.

## Fader supports and coplanarity

A push on a cap goes from the fader's steel frame through its two end screws
into the plate. Each fader sits in a printed frame under the plate: a rib on
each side (the side ledge for faders 1 and M), the front ledge 15.2 mm in front
of its front screw, and a cross rib 13.8 mm behind its rear screw. The screws
are 12.5 and 14 mm in from the ends of the fader, so a support beyond the frame
cannot be closer; the ribs on each side carry the plate at the screws.

- **Cross ribs** run the full width, 1.25 mm beyond the fader's frame end
  (`xrib_gap`), with the ribs' section. They tie into every rib and into both
  side ledges. Where a cross rib meets a rib there is an insert boss, and the
  side ledges take a screw in line with it: six plate screws per cross rib.

![Case from above with the plates off](img/enclosure/supports-top.png)

**Every surface the fader plate rests on is in one plane:** the front ledge,
the side ledges, the ribs, the cross ribs, their bosses, the rib posts, the
seam land and the bend lip. A fader's frame pulled out of straight makes the
lever drag. `check.py` fails the build if any support is off the plane; the
largest distance it finds is 0.0000 mm.

## Seams and fit on the machines

Everything printed must fit the Bambu P1S, and everything cut must fit the
K40.

- **P1S:** the design limit is 250 × 250 mm (`printer_xy_limit`). The case, the
  bezel (204.8 × 34.3 × 6.5) and the printed plates (216.0 × 193.0 and
  216.0 × 61.6) all fit whole.
- **K40:** the bed has not been measured. The plates are split for the stock
  usable area, 220 × 180 (*unverified*), less a 5 mm clamping margin a side:
  210 × 170, either way round (`laser_bed_design = "stock"`). When the bed is
  measured with a tape at the clamp, set `laser_bed_x_measured` and
  `laser_bed_y_measured` and `laser_bed_design = "measured"`; every output
  regenerates. A usable area of 216.2 × 193.2 is enough for the fader plate to
  be one piece.

`build.py` chooses the seams. A seam always lies on a rib line between two
channels, so on the fader plate it has a rib under it. It takes the fewest
seams that fit, and among those the rib between channel 4 and M
(`seam_preference = "master"`), so the master channel reads as its own section.

| Piece | Size with kerf, mm | Fits 210 × 170 |
|---|---|---|
| fader-plate-A (channels 1 to 4) | 169.1 × 193.1 | yes, turned 90°, with 0.9 mm to spare |
| fader-plate-B (channel M) | 55.1 × 193.1 | yes |
| display-plate-A | 169.1 × 61.7 | yes |
| display-plate-B | 55.1 × 61.7 | yes |

**The joint.** Every screw on a seam line sits in a tab of one piece: 12 mm
along the seam, reaching 4 mm across it. The tabs alternate between the two
pieces up the seam, so both pieces are screwed down along it and the tabs key
them together. The pieces have a 0.2 mm gap between them (`seam_gap`). On the
fader plate the seam rib has a 12 mm land on top that both pieces' edges rest
on. No hole or engraving crosses a seam: `check.py` fails the build if one
does.

On the display plate the seam crosses the bezel's opening, so each piece is a
C: a strip below the opening, a strip above it and the plate's end joining
them, with 5.5 mm of ply at each end of the opening. The bezel spans the seam
behind both pieces.

## Display plate and bezel

One wide bezel runs across the five displays, with a column between each pair.
There are two parts, split at the plate's face:

- **The display plate** is a flat 3 mm sheet, 216.0 × 61.6 mm, with one opening
  and ten screw holes. It is laser-cut in wood, or printed ("[Printed test
  plates](#printed-test-plates)").
- **The bezel** is printed: `enclosure/out/display-bezel.stl`,
  204.8 × 34.3 × 6.5 mm, 20 g. It goes through the opening from behind, stands
  1.5 mm proud of the plate's face and carries the five modules on its back.

![The display plate and its bezel](img/enclosure/display-bezel.png)

- **Bezel, on the face:** 204.8 × 31.1 mm, with five windows. At the back
  each is the lit area plus 1.0 mm a side, 31.4 × 16.7 mm (`window_margin`);
  its sides slope outward at 25° to 35.3 × 20.6 mm at the face.
- **Opening in the plate:** 205.0 × 31.3 mm, 0.1 mm a side larger than the
  bezel (`bezel_fit`).
- **Modules:** each goes on from behind, glass towards its window and pins
  towards the faders. The other way up, the display plugs meet the back of the
  case. The firmware's picture is turned to suit
  ([firmware.md](firmware.md#what-it-does)). Behind the plate the bezel has two rails, each 2.0 mm high.
    - **Screw rail,** on the fader side: two M2 × 6 self-tapping screws go
      through the two holes beside the pins into it, 4.8 mm deep. A gap in the
      rail clears the pins' solder joints, which stand up to 1.9 mm off the
      board's front.
    - **Plain rail,** on the far side: the board's other edge lies on it, and
      is not screwed. It has a gap at each module for the glass's ribbon.
- **Nothing touches the glass.** It has 0.5 mm of room round it
  (`glass_clear`) and 0.3 mm in front of it at its thickest
  (`bezel_glass_gap`). The glass is 4.5 mm below the bezel's face.
- **The lit area is not centred on the glass.** Its centre is taken as 2 mm
  nearer the pins (`active_dy`), so the windows are too.
- **The screws end under the bezel's face.** Each pilot hole stops 1.3 mm
  short of it.

![Section through the centre display](img/enclosure/display-bezel-section.png)

**The module** (`oled_1.3`), measured by the owner on 2026-12-21: board
35.5 × 33.7 mm, glass 34.5 × 23 mm, centred on the board and 1.7 to 2.0 mm
thick; the pins' solder joints stand 1.6 to 1.9 mm off the front; the ribbon
folds round the edge away from the pins. The lit area's size (29.42 × 14.70,
from another maker's page) and its place on the glass are *unverified*.

### What holds the bezel

- **Forward:** the two rails flare out at 45° behind the plate, to
  1.6 mm beyond the bezel's long edges, and stop against the plate's back.
- **Backward, in the case:** the bezel is 1.4 mm longer at each end than the
  space between the case's side ledges. With the plate screwed down its ends
  lie on the ledges, and it cannot go back into the case.
- **Backward, on the bench:** eight grip ribs, four on each long side, inside
  the plate's thickness, each 0.15 mm past the printed plate's opening edge
  (`bezel_grip`, an estimate, not tried in a print). Pulling a plug off a
  display on the bench pulls against the ribs alone: hold the bezel. In wood
  the opening is 0.1 mm a side tighter, so the same ribs grip harder.
- No glue and no screws between the bezel and the plate.

### How it prints

Both parts print with the visible face on the bed and no support.

- **Bezel:** as exported, face down. No overhang is past 45° and no wall is
  under 0.8 mm.
- **Plate:** flat. Its two faces are alike.
- **The plate and the bezel are two parts** because one part cannot print
  without support on a visible face.
- **A line shows where the bezel meets the plate:** 0.1 mm a side on the
  laser plate, about 0.2 mm on the printed one. The bezel has no flange over
  the plate's edge.

## Printed test plates

Both plates also come as printed parts, to check how the parts mount and how
they are spaced, and to wire them to the board, before wood is cut.

`enclosure/printplates.py` draws them from the same features as the laser
files, so a dimension corrected in `params.py` moves both.
`uv run python printplates.py` rebuilds only these, in a few seconds.

![Both plates on their bench legs](img/enclosure/printed-plates-bench.png)

| Part | File in `enclosure/out/printed-plates/` | Size, mm | Solid PLA | What it is |
|---|---|---|---|---|
| Channel strip | `channel-strip.stl` | 38.0 × 193.0 × 3.0 | 25 g | Channel 3 of the fader plate on its own: one slot, two fader screw holes, one button hole |
| Fader plate | `fader-plate.stl` | 216.0 × 193.0 × 3.0 | 144 g | The whole fader plate |
| Display plate | `display-plate.stl` | 216.0 × 61.6 × 3.0 | 25 g | The whole display plate: the bezel's opening and ten screw holes |
| Bezel test piece | `bezel-test.stl` | 40.5 × 34.3 × 6.5 | 4 g | The bezel's centre display on its own. **Print it before the bezel** |
| Bench leg | `bench-leg.stl` | 16 across, 45 high | 5 g each | Screws under a plate screw hole, so a plate stands on the bench without the case. Print 14 |

Each has a `.step` beside it. The weights are the solids' volumes at
1.24 g/cm³, so upper limits.

How they differ from the laser plates:

- **One piece each.** The outline, the 3 mm thickness and every hole position
  are the laser plate's. Each drops into the case's pocket and takes the same
  screws.
- **Holes are drawn 0.2 mm larger** (`print_hole_comp`, an estimate), because
  printed holes come out small. The outline is drawn at size.
- **The fader screw holes are countersunk.**
- **No labels and no scale ticks.**

On the bench a leg goes under a plate screw hole, held by the plate's own
M3 × 8 screw: ten under the fader plate (the four corner holes and the six
rib-post holes) and four under the display plate's corners. On the 45 mm legs
there is 18.5 mm under the faders and buttons and 25.3 mm under the display
plugs.

![From below: legs, faders, buttons, the modules on the display plate](img/enclosure/printed-plates-under.png)

Print them as the case ("[Printing](#printing)"), as exported: the fader plate
and the strip with the underside on the bed, which is the face the fader frames
screw against; the bezel face down; the legs wide end down. Leave the slicer's
elephant-foot compensation on: a flared first layer is the edge that has to
pass the case's pocket. PLA is less stiff than birch ply, so a printed plate
tests fit, not feel.

### Print order, and what each print answers

Write each measured value into `enclosure/params.py` with the date and the
status `measured`, rebuild, and reprint what changed.

1. **One bench leg.** Set an M3 insert in it. If it is loose, or will not go
   in square, correct `insert_hole_d` and `insert_hole_depth` before printing
   the other legs or another case.
2. **Channel strip.** Done for the fader's holes (2026-12-22). Still to check
   on it:
    - The lever runs end to end without touching the slot (`slot_w`,
      `lever_across`, `lever_along`) and stands at least 4 mm above the plate
      (`lever_above_frame`).
    - At each stop the lever has the same length of slot left beyond it,
      about 1.5 mm. If not, the travel is not centred on the holes: measure by
      how much. There is no parameter for that offset yet.
    - The button passes its hole without play, the nut tightens on 3 mm with
      thread to spare, and the button's rim covers the hole (`btn_hole_d`,
      `btn_thread_len`, `btn_head_d`). Measure the printed hole: if it is not
      12.0, that corrects `print_hole_comp`, not `btn_hole_d`.
    - The nut clears the fader's rear end (`btn_nut_d`, `btn_gap`).
3. **Bezel test piece.** Fit one display to it with its two screws, which go in
   beside the pins.
    - The two holes beside the module's pins meet the two pilot holes in the
      rail, and the screws stop before they mark the face.
    - The glass goes into its recess without touching it on any side.
    - The board lies flat on both rails: the pins' solder joints sit in the
      screw rail's gap and the flex ribbon in the plain rail's.
    - The window frames the display's lit area (`active_w`, `active_h`,
      `active_dy`, `window_margin`).
4. **Bezel and display plate.** Push the bezel into the plate's opening
   from behind until its two rails stop against the plate's back. Then
   fit all five modules.
    - The bezel goes in by hand and stays in when the plate is turned over.
      If it drops out, raise `bezel_grip`; if it will not go in, lower it.
      Measure the printed opening first: if it is not 205.2 × 31.5, that
      corrects `print_hole_comp`.
    - The bezel's face stands 1.5 mm above the plate's all round, and the
      line between the two is even.
    - A plug goes onto each header from behind without the board's other edge
      lifting off its rail.
5. **Fader plate.** Five faders and five buttons: the spacing under the hand,
   and that neighbouring nuts, ground tabs and wires clear each other.
6. **Wiring.** Cables as in [pcb.md](pcb.md#connectors-and-cables).
   **The board's headers are not keyed. A plug that bridges a 12 V header
   and a signal header can destroy the controller.** Check every plug
   against the silkscreen for header and pin 1 before power.

## Printing

P1S, 0.4 mm nozzle.

| Setting | Value |
|---|---|
| Material | PLA or PETG, black |
| Layer height | 0.20 mm |
| Walls | 4 (the insert holes need the material) |
| Top and bottom layers | 5 and 4 |
| Infill | 15 %, gyroid |
| Supports | None |
| Orientation | Case: floor on the bed, as exported. Bezel: as exported, face down |
| Brim | None for PLA; 5 mm if PETG lifts at the corners |

- Every overhang is 45° or steeper except the bottom line of each keel, which
  the slicer prints as a bridge: between the ribs' posts, 35 mm from rib to rib
  under the cross ribs, and about 50 mm from the outer ribs to the side ledges.
  If a long bridge sags, it is under the plate and carries nothing at its
  lowest line; check the land on top is intact.
- The wall that hides the display plate's rear edge leans 2.6 mm over the
  plate. If it droops, trim it with a blade; it only has to clear the plate.
- **Heat-set inserts:** 38 M3 in the case (24 for the fader plate, 10 for the
  display plate, 4 for the board), in 4.0 mm holes 5.7 mm deep (*unverified*).
  Insert them with the iron at about 220 °C for PLA and 245 °C for PETG, square
  to the hole. The plate inserts are on each plate's normal: tilted 8° on the
  fader plate and 60° on the display plate. An insert pushed in proud lifts the
  plate off the plane; it must finish flush with or below the support's top.

## Laser cutting

The files are SVG and DXF, mm at 1:1, one file per piece. Red hairlines are
cuts, blue hairlines are vector engraving, black fills are raster engraving: the
K40 Whisperer convention, which LightBurn reads as layers. The DXF puts the same
on layers `CUT`, `ENGRAVE_VECTOR` and `ENGRAVE_RASTER`. Cuts are offset by half
of `kerf` (0.15 mm, an estimate) so holes, slots, the bezel's opening and the
pieces' outlines, seams included, come out at size. Leave 5 mm free at every
edge of the bed for the clamp. Cut both pieces of a plate from the same sheet,
so their thickness and colour match across the seam.

Power and speed for 3 mm birch ply have not been found yet: cut, vector
engrave and raster engrave each need a scrap test.

Coupons, in this order:

1. **Kerf comb** (90 × 36 mm). Not kerf-compensated. Measure the outline
   (90.00 nominal) and the square hole (20.00 nominal). The kerf is
   90.00 − outline, and also hole − 20.00; the two should agree. Set `kerf`.
   The 2.7 to 3.3 mm slots show which width a 3 mm offcut of the same sheet
   slides into.
2. **Button hole.** One hole at `btn_hole_d`, its size engraved below it. The
   button should pass with no play, and the nut should tighten on 3 mm.
3. **Fader slot** (34 × 138 mm). One slot and the two fader screw holes, with
   the slot width and screw pitch engraved. Hold a fader against it: the lever
   must run end to end without touching, and the holes must line up with the
   fader's threads.

## Assembly order

1. Heat-set the inserts. **The board does not go into the case as drawn:** the
   ribs cover it from above, and through the display opening the bar at the
   bend is about 9 mm in the way. In the printed case the two centre ribs were
   cut away between the cross rib and the posts in front of it, and the board
   went in from above (2026-12-22). Fit it to its standoffs with four
   M3 × 6 screws.
2. Displays: lay the display plate face down and push the bezel into the
   opening from behind until its two rails stop against the plate's back. Put
   each module on the rails, glass down into its recess and pins towards the
   bend, and fit two M2 × 6 self-tapping screws through the board into the
   screw rail. Snug, not tight: the thread is plastic. Plug each display's
   cable on.
3. Faders: screw each to the fader plate through its two holes, motor towards
   the bend (with a wooden plate in two pieces, A takes faders 1 to 4 and B
   takes M). **Do not over-tighten.** The fader's frame is thin. Tightened
   hard against the plate it bends, and the fader stops running smoothly.
   Tighten until snug, then check that the lever runs freely end to end before
   the next one. Fit the buttons with their nuts.
4. Cables: solder the fader wires to the cut-down pins and make the board ends
   as in [pcb.md](pcb.md#connectors-and-cables). The board headers are
   right-angle; the plugs lie flat. Run fader signal cables to the fader
   headers on the board's right edge, and motor pairs, twisted, to the left
   edge. Keep motor pairs and signal cables apart. Fader cables stay under
   about 25 cm and are tied down so they cannot move, because a touch wire that
   shifts changes its capacitance. There are floor anchors beside both ends of
   each fader, two more in front of the board, and tie slots in the ribs.
   **Check every plug against the silkscreen for header and pin 1 before
   power: a plug bridging a 12 V header and a signal header can destroy the
   controller.**
5. Lay the display plate in, with its bezel, modules and cables, and fit 10 M3 ×
   8 pan-head screws. Lay the fader plate in (with two pieces, A first, then B,
   whose tabs and notches drop over A's) and fit 24. Snug, not tight: a plate
   pulled hard onto one support bends the fader frames screwed to it.
6. Stick on four 12.7 mm rubber feet in the recesses under the floor.

The fader frames have their own ground wire in the fader cable. Neither plate
conducts, so the plates need no earth. Keep metal away from the fader levers.

Power comes in on the USB-C socket. The rear barrel jack is an optional fallback,
and a wrong supply in it can damage the board: read
[pcb.md](pcb.md#automatic-switch-to-the-barrel-jack) before using it.

Do not use cyanoacrylate (super glue) near the displays: its vapour leaves a
white bloom on glass and acrylic. Nothing here needs glue.

### Hardware

| Item | Qty |
|---|---|
| M3 heat-set inserts, 4.0 mm hole, 5.7 mm deep or shorter | 38, and 14 for the bench legs |
| M3 × 8 pan-head screws (plates, bench legs) | 34 |
| M3 × 6 screws (board) | 4 |
| M3 × 6 countersunk screws (faders) | 10 |
| M2 × 6 self-tapping screws for plastic (displays) | 10 |
| Right-angle header strip, 1 × 40, 2.54 mm (Sullins PRPC040SBAN-M71RC) | 3 |
| Rubber feet, 12.7 mm | 4 |
| Cable ties, up to 3.6 mm wide | about 30 |

## Changing the model

`check.py` builds the board from KiCad's STEP export, with blocks for J1, J2,
F1, F2 and C14 at the heights in pcb.md, a block for every cable plug and its
wire room, and blocks for the faders, buttons and display modules from the
parameters. Each is intersected with the case, both plates, the bezel and the
others; overlaps under 1 mm³ are faces touching. Every exported part must be a
valid solid with one shell, and its STL must be closed. What to keep to:

- **Draw supports proud of the plate's underside plane,** by 0.5 mm, and let the
  plate pocket cut them back. A face drawn exactly on that plane coincides with
  the cut.
- **Make the top of an insert boss a cylinder on the plate's normal.** A vertical
  cylinder meets the 8° plane in an ellipse, and the support face's edges then
  intersect at the rib junctions.
- **Run cable-tie slots right through the land on a seam rib.** A slot only as
  wide as the rib is a sealed bubble inside the 12 mm land.
- **Model an exported part in its print orientation,** or write the turn into the
  geometry (`model.bezel_print`). A located transform leaves the STL's nodes one
  float32 step apart, and the STL comes out with open edges.
- **Every printed part prints with its visible face on the bed and no
  support.**

The model also builds variants that are not the design: mute buttons below the
faders, straight board headers, a plinth instead of the rake, 0.96" displays.
The report compares them.

## What is left

**To change in the design**

- **A way in for the board.** The next case needs one: either the two centre
  ribs become a separate part that screws in after the board, or the floor gets
  a removable panel.
- **Fader caps.** Conductive, and not designed. The lever's size is scaled from
  photos.

**To measure**

Write each value into `enclosure/params.py` with the date, set its status to
`measured`, and rebuild. In order of how much each can move:

1. **Fader depths,** with calipers, from the frame's top face: the middle, the
   motor body, the cut-down connector end; the frame's width and the width
   across the ground tabs (`fader_mid_depth`, `fader_motor_depth`,
   `fader_conn_pin_depth`, `fader_body_w`, `fader_conn_w`). The printed case
   leaves 1.0 mm over the display plugs.
2. **Fader lever:** height above the top face, thickness across the slot, size
   along the travel (`lever_above_frame`, `lever_across`, `lever_along`,
   `slot_w`).
3. **Mute button:** the bezel's diameter and height (`btn_head_d`,
   `btn_head_h`), the nut across corners and its thickness (`btn_nut_d`,
   `btn_nut_t`), the usable thread length (`btn_thread_len`), and the body
   diameter (`btn_body_d`). The thread is 11.6 mm across (2026-12-22).
   `btn_nut_d` places the button hole and sets the fader plate's length: a
   smaller nut makes the case shorter front to back, 6 mm at 15, and its
   plates do not fit the case that is printed.
4. **OLED module:** with a full-white picture, the lit area's width and height
   and its distance from the pin edge of the glass (`active_w`, `active_h`,
   `active_dy`).
5. **Kerf and the K40 bed:** the kerf comb, and the bed measured with a tape
   at the clamp (`kerf`, `laser_bed_x_measured`, `laser_bed_y_measured`, then
   `laser_bed_design = "measured"`).
6. **A plugged right-angle header:** the pin centre and the housing's top above
   the board, the housing's length, and the hole row to the housing's face
   (`ra_pin_h`, `ra_plug_top`, `ra_plug_len`, `ra_offset`).
7. **On the board:** the barrel jack's axis height and the USB-C shell's height
   (`jack_axis_h`, `usb_body_h`).
8. **The insert hole** (`insert_hole_d`, `insert_hole_depth`).

**To watch when cutting wood**

- Fader-plate-A has 0.9 mm to spare on a 210 × 170 work area.
- The wood display plate has 5.5 mm of ply at each end of the opening, and the
  K40 seam leaves each of its two pieces a C until the bezel is in.
- The fader screw holes are countersunk by hand.

**Parked:** another front panel, one bent aluminium sheet with side cheeks, is
an unfinished concept in `enclosure/fusion/` (see its `README.md`).
