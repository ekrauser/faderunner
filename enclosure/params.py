"""Every dimension the enclosure is built from, with where it came from.

Status words:
  board       read from hardware/faderunner.kicad_pcb (board/board.json), or docs/pcb.md
  datasheet   from a maker's drawing or datasheet, named in the source
  unverified  from a web page, a listing, a forum or memory: replace with a
              measurement and its date (CLAUDE.md working rules)
  estimate    a working figure with no source; replace with a measurement
  choice      a design choice; change it freely
  owner       an owner decision (docs/design.md, the enclosure brief)
  measured    measured on the part; the source says when and by whom

When a part is measured, change its value here, set status "measured" and
write the date in the source. Then run `uv run python build.py` and every
output regenerates.

All lengths in mm, angles in degrees.
"""

from __future__ import annotations

from dataclasses import dataclass


@dataclass
class Param:
    value: object
    status: str
    source: str
    unit: str = "mm"
    group: str = ""


_P: dict[str, Param] = {}
_group = ""


def _g(name: str) -> None:
    global _group
    _group = name


def p(name: str, value, status: str, source: str, unit: str = "mm") -> None:
    _P[name] = Param(value, status, source, unit, _group)


# ---------------------------------------------------------------- variants
_g("Variants")
p("buttons", "above", "owner",
  "Mute button position on the fader plate: 'above', between fader and display. Owner decision 2026-12-15. "
  "'below' (nearest the user) is the rejected alternative, kept buildable for comparison", unit="")
p("display", "1.3", "owner",
  "Display module: '1.3' (settled for now, five in the drawer). '0.96' is kept only for the width figures. Owner 2026-12-14", unit="")

# ---------------------------------------------------------------- angles
_g("Angles")
p("fader_angle", 8.0, "choice",
  "Fader plate slope from horizontal. From published controllers and ergonomics: "
  "docs/enclosure.md, 'Plate angles'", unit="deg")
p("display_angle", 60.0, "choice",
  "Display plate slope from horizontal. From published controllers and the seated "
  "line of sight: docs/enclosure.md, 'Plate angles'", unit="deg")

# ---------------------------------------------------------------- materials, machines
_g("Materials and machines")
p("plate_t", 3.0, "owner", "Laser plate thickness: 3 mm birch ply or cast acrylic (owner 2026-12-14)")
p("kerf", 0.15, "estimate",
  "K40 kerf in 3 mm ply; cut the kerf comb coupon and set this to the measured value")
p("laser_bed_x", 300.0, "unverified", "K40 nominal bed 300 x 200; stock machines often ~220 x 180 usable. Measure yours")
p("laser_bed_y", 200.0, "unverified", "See laser_bed_x")
p("laser_bed_x_stock", 220.0, "unverified", "Typical usable K40 bed with the stock clamp, from K40 owner reports")
p("laser_bed_y_stock", 180.0, "unverified", "See laser_bed_x_stock")
p("laser_bed_x_measured", None, "estimate",
  "The owner's K40 bed, measured with a tape at the clamp. None until measured; then set laser_bed_design to 'measured'. "
  "The k40-mods work-area expansion may enlarge it later")
p("laser_bed_y_measured", None, "estimate", "See laser_bed_x_measured")
p("laser_bed_design", "stock", "owner",
  "Which K40 bed the plates are split for: 'stock' (220 x 180, default until the bed is measured), 'nominal' "
  "(300 x 200) or 'measured'. Owner brief 2026-12-15: design to the stock area", unit="")
p("laser_clamp_margin", 5.0, "choice", "Margin kept free on every side of the K40 bed for clamping")
p("printer_bed", 256.0, "datasheet", "Bambu Lab P1S build volume 256 x 256 x 256")
p("printer_xy_limit", 250.0, "owner", "Design limit in X and Y on the P1S, for margin (owner brief 2026-12-15); Z uses printer_bed")
p("plate_fit", 0.3, "choice",
  "Gap between a plate's edge and the printed lip round it, per side (owner: about 0.3; tune against the kerf and the print)")
p("lip_above_plate", 0.0, "owner", "Height of the printed lip above the plate's top face (owner: flush by default)")

# ---------------------------------------------------------------- case
_g("Case")
p("wall", 3.0, "choice", "Outer wall thickness")
p("floor", 3.0, "choice", "Floor thickness")
p("front_h", 30.0, "choice",
  "Outer height at the front edge, to the plate top. None: the lowest that leaves 'headroom' above every "
  "cable header and front_h_min at least (build.py solves it); a number forces it")
p("front_h_min", 20.0, "choice",
  "Lowest front height build.py will consider. The solver measures every clearance at this height and raises the "
  "front by the worst shortfall")
p("ledge_w", 7.0, "choice", "Width of the ledge (recess floor) round each plate")
p("ledge_h", 6.0, "choice", "Depth of the ledge's vertical face below the plate, before its 45 deg chamfer")
p("rear_cap_min", 6.0, "choice", "Flat cap behind the display plate, at least this deep (more if the holder needs it)")
p("lip_bar", 6.0, "choice", "Width of the printed strip between the two plates at the bend, on the top surface")
p("lip_depth", 10.0, "choice", "Depth of the bend lip's vertical faces below the plates, before its 45 deg V")
p("rib_t", 3.0, "choice", "Rib thickness, between the faders under the fader plate")
p("rib_h", 10.0, "choice",
  "Rib and cross-rib depth below the plate, before the 45 deg keel. 10 so a 45 deg cone under each insert boss "
  "ends inside the keel (prints without support)")
p("xrib_gap", 1.25, "choice", "Gap between a fader's end and the cross rib behind (or in front of) it")
p("fader_support_gap", 17.0, "choice",
  "Largest distance from a fader's end screw to the nearest support (ledge, lip or cross rib) before a cross rib "
  "is added at that end. Was 6 (owner brief 2026-12-15). The holes are 12.5 and 14 mm in from the fader's ends, so "
  "no support beyond the frame can be that close; the ribs either side of each fader carry the plate there")
p("boss_d", 8.0, "choice", "Boss diameter round each M3 insert")
p("insert_hole_d", 4.0, "unverified",
  "M3 heat-set insert hole. From the owner's own board-case script; "
  "print a test boss and adjust")
p("insert_hole_depth", 5.7, "unverified", "M3 insert hole depth, same source as insert_hole_d")
p("screw_clear_d", 3.4, "choice", "M3 clearance hole in the plates for pan-head screws")
p("screw_head_d", 6.0, "unverified", "M3 pan-head diameter (ISO 7045 gives 5.6 max); used for spacing only")
p("foot_inset", 14.0, "choice", "Foot centre in from the edge of the case's footprint on the floor")
p("foot_d", 12.7, "unverified", "Stick-on rubber foot diameter (3M Bumpon SJ5003 class); recess in the floor")
p("foot_recess", 1.0, "choice", "Depth of each foot recess")
p("tie_w", 4.0, "choice", "Cable-tie slot width (ties up to 3.6 mm)")
p("tie_h", 2.0, "choice", "Cable-tie slot height (ties up to 1.5 mm thick)")
p("floor_clear", 3.0, "choice", "Least gap between a button body and the floor")
p("board_clear", 5.0, "choice",
  "Least gap between anything hanging from the plates and the board's top face (SMD parts and the tact switches "
  "are under 2 mm)")
p("tall_clear", 2.0, "choice", "Least gap above C14, F1 and F2")

# ---------------------------------------------------------------- seams
_g("Seams (plates split to fit the K40)")
p("seam_gap", 0.2, "choice", "Gap between two plate pieces at a seam, total")
p("seam_tab_len", 12.0, "choice",
  "Length along the seam of each tab. Every screw on a seam line sits in a tab of one piece, alternating, "
  "so both pieces are screwed to the rib under the seam")
p("seam_tab_depth", 4.0, "choice", "How far a tab reaches across the seam line (leaves 2.3 mm of ply beyond the screw hole)")
p("seam_land_half", 6.0, "choice", "Half-width of the flat land on top of a seam rib; the pieces' edges rest on it")
p("seam_preference", "master", "choice",
  "Which seam to take when several fit: 'master' takes the rib between channel 4 and M where it can, so the master "
  "channel reads as its own section; 'balanced' takes the most even pieces", unit="")

# ---------------------------------------------------------------- front edge and step-back
_g("Front edge and step-back (mid-century style)")
p("style", "mid-century", "owner",
  "Owner, 2026-12-15: a thick front wall with a large rounded top edge, rounded vertical corners, and the bottom "
  "of the front stepped back so the body seems to float above the desk", unit="")
p("front_wall", 10.0, "choice",
  "Front wall thickness at the top. Carries the fillet with a flat strip of lip left before the plate pocket, "
  "and leaves at least 'wall' at the floor behind the step-back")
p("front_fillet_r", 8.0, "choice",
  "Radius of the rounded front top edge, where the wrists rest. A quarter of the 32 mm front height")
p("lip_flat_min", 2.5, "choice", "Least flat strip of printed lip between the fillet and the fader plate's front edge")
p("corner_r", 10.0, "choice", "Radius of the four vertical corners, seen from above")
p("bottom_chamfer", 1.0, "choice", "45 deg chamfer on every bottom edge (a fillet there would print as an overhang)")
p("stepback", "raked", "owner",
  "How the bottom of the front steps back: 'raked', the front face leaning back from the top edge to the floor. "
  "Owner decision 2026-12-15. 'plinth' (a recessed band at the floor, 45 deg chamfer above it) is the "
  "alternative, kept buildable; 'none' keeps the front vertical", unit="")
p("stepback_sides", False, "owner",
  "Front only (owner, 2026-12-15). True runs the step-back round both sides as well as the front. The side walls thicken by the setback, so the "
  "unit gets wider; the plates do not change", unit="")
p("rake_setback", 6.2, "choice",
  "Raked front: how far back the face is at the floor. The lean follows from it and the front height: 15 deg "
  "at the default 31 mm front (45 is the most that prints without support). Set by the setback, not the angle, "
  "so the front wall left behind it does not shrink when the front gets taller")
p("plinth_h", 5.0, "choice", "Plinth: height of the recessed band at the floor")
p("plinth_setback", 6.0, "choice", "Plinth: how far the band is set back from the face above; a 45 deg chamfer joins them")

# ---------------------------------------------------------------- board
_g("Board (hardware/faderunner.kicad_pcb)")
p("board_w", 100.0, "board", "Board outline, board/board.json")
p("board_d", 100.0, "board", "Board outline, board/board.json")
p("board_t", 1.6, "board", "Board thickness, board/board.json")
p("board_holes", [(4.5, 4.5), (95.5, 4.5), (4.5, 95.5), (95.5, 95.5)], "board",
  "M3 holes 3.2 mm, board-relative (x from left, y from the rear edge)")
p("standoff_h", 6.0, "choice", "Board bottom above the floor; clears the through-hole leads (about 2 mm)")
p("board_rear_gap", 0.5, "choice", "Board rear edge to the rear wall's inner face")
p("board_x_offset", 0.0, "choice", "Board centre left (-) or right (+) of the case centre")
p("usb_x", 60.0, "board", "J1 USB-C centre, board-relative x")
p("usb_proud", 1.0, "board", "J1 shell past the board's rear edge (footprint 'PCB edge' line)")
p("usb_body_w", 8.94, "board", "J1 shell width, footprint fab outline")
p("usb_body_h", 3.26, "unverified", "J1 shell height above the board; SHOU HAN TYPE-C 16PIN 2MD(073), from memory of the LCSC drawing")
p("usb_open_w", 12.5, "choice", "Rear-wall opening for the USB-C plug's overmould")
p("usb_open_h", 7.0, "choice", "Rear-wall opening height for the overmould")
p("jack_x", 14.65, "board", "J2 barrel jack centre, board-relative x (footprint body 9.3 to 20.0)")
p("jack_proud", 1.2, "board", "J2 body past the board's rear edge")
p("jack_w", 9.0, "datasheet", "PJ-002AH body width (footprint fab outline, from the maker's drawing)")
p("jack_h", 11.0, "board", "PJ-002AH height above the board, docs/pcb.md")
p("jack_axis_h", 6.5, "unverified", "Barrel axis above the board; from memory of the Same Sky PJ-002AH drawing")
p("jack_plug_d", 11.0, "choice", "Rear-wall opening for the barrel plug's overmould, centred on the axis")
p("leds_x", [68.65, 73.25, 77.85, 82.95], "board", "LED1..LED4 (USB, 12V, LINK, FAULT) centres, board-relative x")
p("led_names", ["USB", "12V", "LINK", "FAULT"], "board", "Status LED labels, docs/pcb.md", unit="")
p("led_y", 1.95, "board", "Status LEDs, distance in from the rear edge")
p("led_hole_d", 2.2, "choice", "Hole in the rear wall per status LED")
p("usb_pads_x", [(49.0, 54.0), (66.0, 71.0)], "choice",
  "Support pads under the rear edge either side of J1's shell legs (legs at x 55.7 and 64.3)")
p("tall_parts", {"C14": 20.0, "F1": 16.8, "F2": 13.7, "J2": 11.0}, "board",
  "Heights above the board, docs/pcb.md 'Soldered by the owner'")

# ---------------------------------------------------------------- cables
_g("Cables")
p("headers", "right_angle", "owner",
  "Board pin headers: 'right_angle', to save vertical space. Owner decision 2026-12-15. 'straight' is the "
  "alternative, kept buildable. Same holes either way; the owner solders them", unit="")
p("plug_h", 16.5, "unverified",
  "Straight header: top of a DuPont-style housing above the board: 2.54 mm header plastic plus a 14 mm housing. Measure a plugged lead")
p("headroom", 30.0, "owner",
  "Straight header: space wanted above each header for plug and bend (brief: 'about 30 mm, check it')")
p("ra_pin_h", 2.5, "unverified",
  "Right-angle header: pin centre above the board. Owner brief estimate; Sullins PRPC...SBAN-M71RC insulator is 2.50")
p("ra_plug_top", 6.0, "unverified", "Right-angle header: top of the flat DuPont housing above the board (owner brief estimate)")
p("ra_plug_len", 14.0, "unverified", "Right-angle header: housing length along the pins (owner brief estimate)")
p("ra_offset", 3.0, "estimate",
  "Right-angle header: hole row to the housing's mating face (the insulator lies between). Measure on a soldered header")
p("ra_wire_room", 8.0, "choice",
  "Right-angle header: room kept clear beyond the housing, at the housing's height, for the wire to bend in the board's plane")
p("plug_clear", 4.0, "choice", "Right-angle header: least gap above a housing's top")
p("header_dirs", {"motor": "left", "led": "left", "fader": "right", "display": "front", "switch": "rear"}, "choice",
  "Right-angle plug direction per header group, from board.json positions: motor and LED column outward (left), "
  "fader column outward (right), display row forward, switch row rearward", unit="")
p("j3", "unfitted", "choice",
  "J3 DEBUG header. 'unfitted' (default): with right-angle switch plugs, J103 and J203 run rearward over J3's "
  "holes, and forward J3 would hit the switch headers, so no direction is clear. Programming is over USB "
  "(docs/pcb.md, 'Programming'). 'straight' models a straight header with no plug, which collides", unit="")

# ---------------------------------------------------------------- fader
_g("Fader: Behringer MF100T")
p("fader_travel", 100.0, "datasheet", "Behringer product page, 0701-ABV")
p("fader_body_len", 146.5, "datasheet",
  "Overall, the motor's bracket included: 72.5 from the middle of the travel to the motor end, 74 to the connector "
  "end. Soundwell's drawing of the SM10001 (Adafruit 5466), the maker stamped on the owner's faders; the hole pitch "
  "and thread agree with them")
p("fader_body_w", 16.6, "unverified",
  "Frame width. Retailer photo, scaled from the 146 mm listing, 2026-12-15. OpenFader's footprint says 17; the "
  "listing's 18 probably includes the ground tabs")
p("fader_conn_w", 18.0, "unverified",
  "Width at the connector end, across the bent frame-ground tabs: the listing's 18 (Bax-shop, read 2026-12-14)")
p("fader_mid_depth", 7.0, "unverified",
  "Middle of the body below the frame's top face: rail and track only. Retailer photo, scaled from the 146 mm listing, 2026-12-15")
p("fader_motor_zone_len", 44.0, "datasheet",
  "Motor end: length along the fader of the deep zone, to the inner face of the motor's terminal board. Soundwell's "
  "SM10001 drawing: the motor's pins are 29.55 from the middle of the travel")
p("fader_motor_depth", 21.0, "unverified",
  "Motor end: motor body below the top face. Retailer photo, scaled from the 146 mm listing, 2026-12-15")
p("fader_motor_pin_depth", 26.5, "choice",
  "Motor end: the motor's two pins cut down to the black board they stand on, which reaches 26 below the top face. "
  "Uncut they reach 29.5 and meet the display plugs on the controller board (Soundwell's SM10001 drawing)")
p("fader_motor_pin_len", 3.0, "estimate",
  "Strip along the fader that the motor's terminal board and pins occupy, at the inner end of the motor zone")
p("fader_conn_zone_len", 12.0, "unverified",
  "Connector end: zone length (photo: 10 to 12). Drawn from the frame's end, which is conservative: the photo puts "
  "the housing about 6 mm in. Retailer photo, scaled from the 146 mm listing, 2026-12-15")
p("fader_conn_depth", 13.0, "unverified", "As fader_conn_pin_depth: the housing is off")
p("fader_conn_pin_depth", 13.0, "unverified",
  "Connector end, its plastic housing off and its four pins cut down (owner, 2026-12-22): pin tips below the top "
  "face. Scaled from the owner's photo, about 12. Uncut, with the housing, it is 30")
p("fader_pins", "full", "choice",
  "'full': the motor's terminal board and both sets of pins are modelled, at the depths they are cut to; 'trimmed' "
  "leaves the terminal board out. Wires are soldered to the pins; there is no plug on the fader", unit="")
p("fader_below_clear", 1.0, "choice",
  "Least gap below a fader's deepest point to anything below it. It was 5 before the case was printed; with the "
  "motors at the rear the printed case leaves 1.0 to 1.8 over the display plugs and the fuse F2")
p("lever_above_frame", 7.2, "unverified",
  "Lever above the frame's top face (the plate sits on that face). Retailer photo, scaled from the 146 mm listing, 2026-12-15")
p("lever_along", 8.0, "unverified",
  "Lever stem along the travel, where it passes through the plate. Scaled from the owner's photo with the 120 mm "
  "hole pitch, 2026-12-21. The T-bar on top of the stem scales to 18 mm long")
p("lever_across", 1.6, "estimate", "Lever thickness across the slot")
p("slot_w", 3.0, "estimate", "Fader slot width in the plate")
p("slot_extra", 1.5, "choice",
  "Slot length beyond travel plus lever, per end. 1.5 leaves 1 mm of plate between the slot and a fader screw's "
  "countersink at the top face")
p("fader_screws", True, "choice", "Screw the fader to the plate through its two threaded holes", unit="")
p("fader_screw_pitch", 120.0, "measured",
  "Between the fader's two M3 threaded holes, centre to centre. Settled: a fader fits the printed channel strip "
  "(owner, 2026-12-22)")
p("fader_hole_offset", 0.75, "datasheet",
  "How far the midpoint of the two holes, which is the middle of the travel, is from the middle of the overall "
  "length, towards the motor end. Soundwell's SM10001 drawing")
p("fader_screw_d", 3.4, "measured",
  "Clearance hole for the fader's M3 screws. Settled on the printed channel strip (owner, 2026-12-22)")
p("fader_csk_d", 6.6, "measured",
  "Countersink diameter for the fader's M3 x 6 flat-head screws, 90 degrees, at the top face. The screws must be "
  "countersunk. Settled on the printed channel strip (owner, 2026-12-22). Printed plates only: a wooden plate is "
  "countersunk by hand")
p("fader_pins_end", "front", "owner",
  "Which end of the fader the pot and touch pins are at. The motor is at the rear, by the button, and the pins at "
  "the front are cut down (owner, 2026-12-22: 'the motor was always supposed to be at the top edge')", unit="")

# ---------------------------------------------------------------- mute button
_g("Mute button: DMWD illuminated momentary")
p("btn_hole_d", 12.0, "measured",
  "Panel hole: the button's thread and 0.4 mm. The thread is about 11.6 mm across (owner, measured in hand, "
  "2026-12-22); the button is sold as 1/2 in. Replaces the unverified 16. Cut the button coupon")
p("btn_head_d", 19.0, "unverified", "Bezel diameter above the plate")
p("btn_head_h", 3.0, "unverified", "Bezel height above the plate")
p("btn_body_d", 11.6, "estimate",
  "Body diameter below the plate. Not measured. The nut goes on over the body from behind, so the body is no "
  "wider than the 11.6 mm thread (btn_hole_d)")
p("btn_depth_below_bezel", 22.0, "measured",
  "From the underside of the bezel (the part on the outside of the faceplate) to the end of the attached wires. "
  "Owner, measured 2026-12-15, approximate, with wires attached; the owner could shorten it a little")
p("btn_body_len", None, "measured",
  "Body, terminals and wires below the plate's underside. None: derived, btn_depth_below_bezel less plate_t "
  "(19 with the 3 mm plate), so it follows a change of plate thickness; a number overrides. Replaces the "
  "unverified 32 (owner measurement, 2026-12-15)")
p("btn_nut_d", 21.0, "unverified",
  "Nut across corners. It places the button hole and sets the fader plate's length: at 15 the case is 6 mm "
  "shorter front to back, and its plates do not fit the case that is printed (2026-12-22)")
p("btn_nut_t", 3.0, "unverified", "Nut thickness")
p("btn_thread_len", 10.0, "unverified", "Usable thread below the bezel; must exceed plate + nut + washer")
p("btn_washer_t", 1.0, "unverified", "Lock or rubber washer under the nut")
p("btn_gap", 4.0, "choice", "Clearance between the button's nut and the fader body or a screw head")

# ---------------------------------------------------------------- displays
_g("Displays")
p("oled_1.3", {
    "board_w": 35.5, "board_h": 33.7, "board_t": 1.2,
    "glass_w": 34.5, "glass_h": 23.0, "glass_t": 2.0, "glass_dy": 0.0,
    "active_w": 29.42, "active_h": 14.70, "active_dy": -2.0,
    "holes": [(-15.15, -14.0), (15.15, -14.0), (-15.15, 14.0), (15.15, 14.0)], "hole_d": 2.5,
    "header_dy": -15.25, "back_parts_h": 2.5, "joint_h": 1.9, "joints_w": 10.0, "ribbon_w": 17.0, "shift": 3.5,
}, "measured",
  "1.3in 128x64 I2C module, '1.30\" IIC Ver 3.0', pins towards the faders: the other way up, the plugs meet the back of the case. Owner, "
  "2026-12-21: glass 34.5 x 23, centred on the board, 1.7 to 1.9 above it and 2.0 at most; the pins' solder "
  "joints stand 1.6 to 1.9 off the front (joint_h). Board and holes from the owner's drawing, the same day. Not "
  "measured: active_w and active_h (Pololu's 1.3in SH1106 page) and active_dy, the lit area's centre from "
  "the glass's, from the usual 1.3in panel (lit area 2.1 in from the glass's pin edge); it agrees with the owner's "
  "'top 19.2 is the usable screen minus a bit at the top'. dy is up, away from the faders. joints_w and ribbon_w "
  "(the notch the ribbon folds through) are scaled from the drawing. shift moves the module in the display plate "
  "up or down", unit="")
p("oled_0.96", {
    "board_w": 27.3, "board_h": 27.8, "board_t": 1.2,
    "glass_w": 26.7, "glass_h": 19.3, "glass_t": 1.7, "glass_dy": 0.0,
    "active_w": 21.74, "active_h": 10.86, "active_dy": -1.8,
    "holes": [(-11.75, -11.9), (11.75, -11.9), (-11.75, 11.9), (11.75, 11.9)], "hole_d": 2.2,
    "header_dy": -12.4, "back_parts_h": 2.5, "joint_h": 1.4, "joints_w": 10.0, "ribbon_w": 14.0, "shift": 0.0,
}, "unverified",
  "0.96in 128x64 I2C module, four-pin, pins towards the faders. Typical listing figures, from memory; glass_t is 1.4 plus "
  "0.3 for the tape under it; active area from the "
  "SSD1306 0.96in glass (21.74 x 10.86)", unit="")
p("window_margin", 1.0, "choice",
  "Each bezel window, at the back of the lip: the glass's active area plus this per side. 1.0 allows for the lit "
  "area's position on the glass, which is not measured; what shows round the picture is black glass")
p("window_r", 0.8, "choice", "Window corner radius, at the back of the lip")
p("module_gap", 2.5, "choice", "Gap between neighbouring display modules")
p("ribbon_edge", "far", "owner",
  "Which board edge the glass's flex ribbon folds round: 'header' (the pin-header edge) or 'far' (the owner's "
  "drawing, 2026-12-21). The module's two screws go in the holes on the other edge")
p("plug_back_h", 16.5, "unverified", "DuPont housing behind the module's header, as plug_h")
p("m2_pilot_d", 1.7, "choice", "Pilot hole for an M2 self-tapping (plastite) screw")
p("m2_len", 6.0, "choice",
  "M2 self-tapping screw length: two per module, from behind, through the board into the bezel")
p("joint_clear", 0.7, "choice",
  "Room in front of the pins' solder joints, and 1.5 each side, in the gap cut for them through the screw rail")
p("ribbon_clear", 1.0, "choice", "Room each side of the ribbon, in the gap between the lower rail's pieces")
p("glass_clear", 0.5, "choice",
  "Room round the glass in the back of the bezel, per side. The screws place the module; nothing bears on "
  "the glass")
p("module_room_side", 0.3, "choice",
  "Room kept beside each module board when the display plate is laid out (it was the holder's pocket clearance)")
p("module_room_ends", 2.4, "choice",
  "Room kept above and below the row of modules when the display plate is laid out. With the 33.7 board it keeps "
  "the display plate the length it was first printed")
p("module_room_back", 2.6, "choice",
  "Room kept behind the modules' back-side parts when the display plate's length and the rear of the case are "
  "laid out. With the board 2.0 behind the plate it gives 8.3 mm, which keeps the case as it was first printed")

# ---------------------------------------------------------------- display bezel
_g("Display bezel")
p("bezel", "wide", "owner",
  "One wide bezel across the five displays, with a column between each pair (owner, 2026-12-21). A printed "
  "part of its own that carries the modules and goes through one opening in the display plate from behind. "
  "As one part with the plate it cannot be printed without support on its face", unit="")
p("bezel_proud", 1.5, "owner", "Bezel: height above the display plate's face. The exterior the owner approved, 2026-12-21")
p("bezel_lip", 4.2, "owner",
  "Bezel: thickness in front of the glass, face to back of the lip. With bezel_flank it sets how much wider "
  "each window is at the face. The exterior the owner approved, 2026-12-21")
p("bezel_flank", 25.0, "owner",
  "Slope of the windows' sides, from the plate's normal: each window widens towards the face, so the lit area "
  "is not hidden from the side. More than the 22 deg at which the window's back edge starts to hide it. The "
  "exterior the owner approved, 2026-12-21", unit="deg")
p("bezel_rim", 7.2, "choice",
  "Bezel beyond the windows above and below, from each window's back edge (5.2 of face is left beyond the "
  "window at the face). 0.9 more face than the exterior the owner approved on 2026-12-21, so the lower rail is 1.5 thick beside the "
  "glass")
p("bezel_end", 10.7, "owner",
  "Bezel beyond the outer windows at each end, from the window's back edge (8.7 of face at the face). The "
  "exterior the owner approved, 2026-12-21")
p("bezel_glass_gap", 0.3, "choice",
  "Gap between the glass, at its thickest, and the back of the lip. The bezel never touches the glass")
p("bezel_fit", 0.1, "choice",
  "Gap between the bezel and the display plate's opening, per side, on the laser plate (the kerf is allowed "
  "for separately). The printed plate's opening is print_hole_comp wider and taller again")
p("bezel_grip", 0.15, "estimate",
  "How far each grip rib on the bezel's long sides stands past the printed plate's opening edge: the plate's "
  "long strips spring apart by this and hold the bezel. A laser plate's opening is tighter by half of "
  "print_hole_comp. Not tried in a print")
p("bezel_ledge_gap", 0.5, "choice",
  "Behind the plate, the bezel's ends stay this far inside the case's side ledges. In front of the ledges "
  "the bezel's ends lie on them")

# ---------------------------------------------------------------- layout
_g("Layout")
p("pitch", None, "choice",
  "Channel pitch, shared by both plates. None: the smallest that fits the display module, the fader and the "
  "button (about 38 mm with the 1.3in module); a number forces it")
p("side_margin", 6.0, "choice", "Plate edge to the outer channel's widest part")
p("front_margin", 1.25, "choice",
  "Front ledge to the fader's front end. With the same between its rear end and the cross rib it shares out the "
  "2.5 mm of room in the printed case")
p("rear_margin", 2.0, "choice",
  "Last part below the fader plate to the bend lip's ledge. 2 puts the lip 5 mm from a rear fader screw with "
  "buttons below")
p("display_margin", 3.0, "choice", "Display module to the front and rear ledges of the display plate")
p("display_side_room", 13.95, "choice",
  "Plate beyond the outer modules at each side: 7 for the case's side ledge, the rest for the bezel's ends. "
  "It makes the bezel's ends reach 1.4 mm over the ledges, which is what keeps the bezel from going back "
  "into the case")
p("plate_screw_inset", 4.0, "choice", "Plate screw centre to the plate edge; leaves 2.3 mm of ply beside a 3.4 mm hole")
p("label_h", 5.0, "choice", "Height of the engraved channel labels")
p("labels", ["1", "2", "3", "4", "M"], "owner", "Channel labels, left to right; master on the right", unit="")

# ---------------------------------------------------------------- printed test plate
_g("Printed test plate (printplates.py)")
p("print_hole_comp", 0.2, "estimate",
  "Printed plates and strip only: added to every hole's diameter, every slot's width and the bezel "
  "opening's width and height, because printed holes come out small. The outline is not changed. Measure "
  "the channel strip's button hole and adjust")
p("bench_leg_h", 45.0, "choice",
  "Screw-on bench leg: height under the plate. The fader's deepest point with full pins (30) plus 15 for "
  "the solder joints and the wires")
p("bench_leg_base_d", 16.0, "choice", "Bench leg: diameter at the bench")
p("bench_leg_neck", 12.0, "choice",
  "Bench leg: length of the straight top, boss_d across, so it clears what hangs under the plates and is a "
  "test boss for the M3 insert hole")


def get(name: str):
    return _P[name].value


def set_value(name: str, value) -> None:
    if name not in _P:
        raise KeyError(f"no parameter {name!r}")
    _P[name].value = value


def all_params() -> dict[str, Param]:
    return _P


def table_md(statuses: tuple[str, ...] | None = None) -> str:
    """Markdown table of the parameters, optionally only some statuses."""
    rows = ["| Parameter | Value | Status | Source |", "|---|---|---|---|"]
    for k, v in _P.items():
        if statuses and v.status not in statuses:
            continue
        val = v.value
        if isinstance(val, dict):
            val = ", ".join(f"{a}={b}" for a, b in val.items() if not isinstance(b, list))
        unit = f" {v.unit}" if v.unit and isinstance(v.value, (int, float)) and not isinstance(v.value, bool) else ""
        rows.append(f"| `{k}` | {val}{unit} | {v.status} | {v.source} |")
    return "\n".join(rows)
