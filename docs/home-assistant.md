---
title: faderunner Home Assistant lights
type: architecture
status: draft
---

# Home Assistant lights

**Status, 2026-12-22: steps 1 to 3 of five are built** ([Order of work](#order-of-work)).
The app's side and the board's work on pretend lights, in `--demo`, and the
app's connection works against a throwaway broker on the PC. On the board
itself a light has not been seen; it runs firmware 0.4.3,
and a light needs 0.4.0 or later. The app has never connected to a real
house's broker, and the Home Assistant side below has not been set up. What is
still to decide is at the [end](#to-decide).

A fader can hold a light in place of a program: the lever is its brightness, the
button turns it on and off, and the lever moves when the light is changed from
anywhere else. Lights and programs sit side by side in the mixer mode.

## How it works

```text
fader -- USB --> tray app -- MQTT --> Mosquitto --> automation --> light
                 tray app <-- MQTT -- Mosquitto <-- automation <-- light
```

- **Home Assistant tells the app about its lights, and takes one kind of
  command: set this light.** Two automations do it. The app gets no Home
  Assistant user and no token.
- **A light is offered by giving it the label `faderunner`** in Home Assistant,
  on the light's own settings page. The app then lists it.
- **Which fader has it is chosen in the app,** on the Faders page, like
  "Microphone" is now. The PC owns assignment ([design.md](design.md)).
- It all runs on the LAN, so it works with the internet down.

### Why not MQTT discovery

[design.md](design.md#sources-and-modes) planned on MQTT discovery. Discovery
tells Home Assistant about a device's own entities. It does not tell the device
about Home Assistant's lights, which is what a fader needs.

| Way | Why not |
|---|---|
| Discovery: the app offers "Fader 3" as a number, and automations tie it to a light | Assignment would live in Home Assistant, one automation per fader, and the display would not know the light's name |
| Talking to Zigbee2MQTT's topics directly | Reaches Zigbee lights only, and not lights on other integrations or light groups |
| `mqtt_statestream` | States only, no commands. Set up in YAML with a filter of its own, one topic per attribute |
| Home Assistant's own API | Needs a user and a token |

## Messages

Three topics. None is retained: a kept command would be carried out again after
a restart, and a kept state could be hours old.

| Topic | From | Payload |
|---|---|---|
| `faderunner/ask` | App | Empty. "Send me the lights", when it connects |
| `faderunner/lights` | Home Assistant | Every labelled light that can be reached, in one message |
| `faderunner/lights/set` | App | One command for one light |

```json
{"lights": [
  {"id": "light.loft_couch", "name": "Couch lamp", "area": "Loft",
   "on": false, "brightness": null, "dimmable": true}
]}
```

```json
{"id": "light.loft_couch", "on": true, "brightness": 128}
{"id": "light.loft_couch", "on": false}
```

- Brightness is Home Assistant's own 1 to 255. The app turns it into the
  fader's 0 to 1000.
- **The whole list goes out each time** a light changes, when asked, when Home
  Assistant starts, and once a minute. A light that loses its label or drops off
  the network is missing from the next list, so nothing has to be cleaned up.
- The once-a-minute message is needed: the light triggers skip a change that
  starts from "unavailable", so a light that comes back would otherwise go
  unnoticed.
- **No list for 3 minutes means the lights are gone.** Their faders go empty
  and a hand on them does nothing. The same happens at once if the broker drops
  the connection.

## In Home Assistant

These are the two automations as they would be created. The template was rendered
against real lights on 2026-12-22, on Home Assistant 2026.12.2, and gave the JSON above; the three light
triggers were accepted as valid. Neither automation has been created.

```yaml
alias: "Faderunner: send the lights"
mode: restart
triggers:
  - trigger: light.turned_on
    target: {label_id: faderunner}
  - trigger: light.turned_off
    target: {label_id: faderunner}
  - trigger: light.brightness_changed
    target: {label_id: faderunner}
    options: {threshold: {type: any}}
  - trigger: mqtt
    topic: faderunner/ask
  - trigger: homeassistant
    event: start
  - trigger: time_pattern
    minutes: "/1"
actions:
  - action: mqtt.publish
    data:
      topic: faderunner/lights
      qos: 1
      retain: false
      payload: >-
        {% set ns = namespace(lights=[]) %}
        {% for id in label_entities('faderunner') | select('match', 'light\\.') | sort %}
          {% set s = states[id] %}
          {% if s and s.state in ['on', 'off'] %}
            {% set ns.lights = ns.lights + [{
              'id': id, 'name': s.name, 'area': area_name(id),
              'on': s.state == 'on',
              'brightness': s.attributes.get('brightness'),
              'dimmable': s.attributes.get('supported_color_modes', []) != ['onoff']}] %}
          {% endif %}
        {% endfor %}
        {{ {'lights': ns.lights} | to_json }}
```

```yaml
alias: "Faderunner: set a light"
mode: queued
max: 25
triggers:
  - trigger: mqtt
    topic: faderunner/lights/set
conditions:
  - condition: template
    value_template: >-
      {{ trigger.payload_json is defined
         and trigger.payload_json.id is defined
         and trigger.payload_json.id.startswith('light.')
         and trigger.payload_json.id in label_entities('faderunner') }}
actions:
  - choose:
      - conditions: "{{ not trigger.payload_json.on }}"
        sequence:
          - action: light.turn_off
            target: {entity_id: "{{ trigger.payload_json.id }}"}
      - conditions: "{{ trigger.payload_json.brightness is defined }}"
        sequence:
          - action: light.turn_on
            target: {entity_id: "{{ trigger.payload_json.id }}"}
            data: {brightness: "{{ trigger.payload_json.brightness | int }}"}
    default:
      - action: light.turn_on
        target: {entity_id: "{{ trigger.payload_json.id }}"}
```

The condition is the limit on what the app can do: a light without the label
cannot be touched, and nothing but on, off and brightness can be asked for.

The label has to be on the light, not on its device: `label_entities` returns
the entities that carry the label themselves.

## The broker

- **Address:** the broker's own, port 8883, TLS. The app verifies the
  certificate as usual and has no "ignore errors" switch.
- **Login:** a local login, `faderunner`, in the Mosquitto app's `logins`
  option. That is a broker account, not a Home Assistant user. The broker also
  accepts Home Assistant users; this does not use one.
- **The password** is typed into the app once and kept with Windows' own
  encryption for the signed-in user (DPAPI), in a file under
  `%LOCALAPPDATA%\Faderunner`. It does not go into `config.json`, the log or git.

### The app's connection

Built. The address, the port and the login are typed on the control window's
Home Assistant page and kept in `config.json` under `homeAssistant`. With no
address there, the app sends nothing to a network for lights.

![The Home Assistant page](img/app/home-assistant.png)

*The page on the pretend lights of `--demo`.*

- **The password** is typed on the page and kept with "Keep it", in
  `%LOCALAPPDATA%\Faderunner\broker-password.bin`, encrypted by Windows for
  the signed-in user (`ProtectedData`, `DataProtectionScope.CurrentUser`). The
  page never shows it again. "Forget it" deletes the file. A file this user
  cannot decrypt on this PC is said on the page, and the password is typed
  again.
- **Always TLS.** The certificate is checked for its name, its dates and its
  authority, and nothing is sent until it is accepted: no login, no password.
- **Whether the certificate was revoked is not asked.** .NET does not ask
  unless told to, the question needs the internet, and the lights are to work
  with the internet down.
- MQTT 3.1.1, a clean session, a keep-alive of 15 s. The client ID is
  `faderunner` and the PC's name in letters and digits, 23 characters at most,
  which every broker has to accept. It subscribes to `faderunner/lights` and
  publishes at QoS 1.
- **It connects again by itself,** after 1 s and then twice as long each time,
  up to a minute. A refused login is the exception: it is not repeated until
  the address, the login or the password changes, or "Try again" is pressed.

What the page says when something is wrong. Each row is a test in
`Faderunner.App.Tests/MqttHomeTests.cs`, against MQTTnet's own broker on the
PC's loopback address, with certificates the test makes:

| What is wrong | The page says |
|---|---|
| The password, or the login's name | The broker refused the login "faderunner": wrong name or password. |
| The broker closes the connection | The connection to the broker was lost: the broker closed it. Trying again in 1 s. |
| The certificate's authority is not one this PC trusts | The broker's certificate was not accepted: it is not signed by an authority this PC trusts. Nothing was sent to it. |
| The certificate is for another name | The broker's certificate was not accepted: it is for broker.example, not for localhost. |
| The certificate has run out | The broker's certificate was not accepted: it ran out on 2027-02-09. |
| Nothing listens at the address | Nothing answers at 127.0.0.1, port 8883. |
| The name does not exist | The name no-such-broker.invalid was not found. |
| The port is the broker's one without TLS | It names the address and the port, says it does not speak TLS, and that the port for that is usually 8883. |

Not tried: a connection that dies without a word, such as a pulled cable. The
keep-alive should find it within 15 to 25 s.

### Setting up the broker

- **Restart Mosquitto when its certificate is renewed.** It goes on serving the
  old one until then, and the app stops connecting on the day that one runs out.
- **A broker login can reach every topic** unless the broker has an access list,
  so the `faderunner` password could also command Zigbee2MQTT. A list fixes
  that, but it applies to every client at once: any login left out of it loses
  its access.

## What the fader does

| Hand or event | Result |
|---|---|
| Move the lever | Brightness, at most 5 commands a second, and always the last position |
| Lever to the bottom | Off. The lever stays at the bottom |
| Lever moved while the light is off | On, at that brightness (owner, 2026-12-22) |
| Button | On or off. On goes back to the last brightness |
| The light is changed elsewhere | The lever moves there |
| The light is turned off elsewhere, or with the button | The lever stays, and the display says it is off |
| The light cannot dim | The lever switches it: on above the middle, off below. It rests at an end |
| The light, Home Assistant or the broker is away | The fader is empty |

- **An off light has no brightness in Home Assistant.** The app remembers the
  last one it saw. For a light it has never seen lit, the lever rests at the
  bottom and the button sends "on" without a brightness.
- **A hand that only rests on the lever of an off light does not light it.**
  The lever has to be 2 % of its travel from where it rests (`WakeTravel`).
  The 2 % is a guess: the noise of a resting lever is not measured.
- **After a pull to the bottom, the last brightness can be a low one:** the one
  the light reported on the lever's way down. The button brings that one back.
- **Some lights are on with no brightness:** a bulb in an
  effect can be. They are shown at the last known level, or at the
  top.
- **The lever shows what the light did, not what was asked for.** After a hand
  lets go, answers to its earlier positions are ignored for a moment (`Settle`,
  1 s in the code; a real value needs measuring). Then the lever goes to what
  Home Assistant reports, so a command that was lost or not obeyed shows.
- A light never takes a fader by itself. Only programs do that.

### On the display and the button

The app tells the board what each channel holds: `SLOT` has a **kind** field,
program, output, microphone or light ([protocol.md](protocol.md#numbers)). That
is protocol 3 and firmware 0.4.0.

| On | Off |
|---|---|
| ![](img/displays/light.png) | ![](img/displays/light-off.png) |

*Drawn by the firmware's own code. Not seen on a panel yet.*

- A light shows a lit bulb at the top right, and no meter.
- Off, it shows "Off" in the lit band where a program shows "Muted", with a
  bulb that is not lit. The level in the band is where the lever rests.
- Its button is lit while the light is on. For a program it stays lit while
  muted.
- The speaker or microphone on the master's display comes from the same field.
  Before, the board guessed it from the English name of the sound device.

`--demo-lights` runs the app on the board with the pretend lights, so all of
this can be seen there with the house left out
([bench.md](bench.md#a-light-on-a-fader)).

## In the app

Built, and tested in `HomeAssistantLightsTests.cs`:

- `HomeAssistantLights` in `Faderunner.Core/Lights`: reads the list, writes the
  commands, limits their rate, and drops the lights when the list stops or the
  broker goes. There is no network in it: whoever holds the connection hands
  it what arrives and sends what it publishes.
- `LightSource`: one light as an `IFaderSource`, with the rules of
  [What the fader does](#what-the-fader-does).
- **A source says what kind it is:** program, output, microphone or light, and
  the app passes that to the board. For a light, muted means off, and its
  button is lit while it is on. The looks set on the "Lights and displays"
  page apply the other way about: the one for a muted channel is the one for a
  light that is on.
- **Faders page:** each fader's list has the lights, under the area each is
  in.
- `config.json` keeps the light by its entity ID: `"faders": {"4":
  "light.loft_couch"}`. A fader given a light is that light's alone. While
  the light is away (Home Assistant down, the entity renamed) the fader is
  empty, no program moves in, and the Faders page says which light it waits
  for.
- **The app reads only what looks like a light:** an entry whose ID is not
  `light.` and an entity name is left out, and it keeps at most 64 lights heard
  of since it started. A list that is not JSON, or has no `lights`, changes
  nothing and is said in the log once.
- `--demo` has a house that does not exist (`DemoHome.cs`): seven lights, one
  of them on fader 4, speaking the messages above. `--demo-lights` puts the
  same house on the real board and the real Windows audio, with a settings
  file of its own.
- **The MQTT connection** is `MqttHome.cs` in `Faderunner.App`, with
  **MQTTnet** 5.2.0 (NuGet, MIT licence, built for .NET 10). How it behaves is
  under [The app's connection](#the-apps-connection).
- **The Home Assistant page:** address, port, login, password, "Connected" or
  what is wrong, the lights Home Assistant offers with the fader each is on,
  and the faders that wait for a light that is not offered. A click on a light's
  row switches it, and dragging across the row dims it, on a fader or not. It
  sends the same commands as a fader does.

## Order of work

| Step | Done when | State |
|---|---|---|
| 1. App logic and pretend lights | Tests pass. `--demo` shows a light on a fader. Touches neither the house nor the board | Built 2026-12-22 |
| 2. The kind field, bulb and "Off" | Firmware tests and the emulator pass, and it is seen on the board | Built 2026-12-22, and the tests and the emulator pass. Not seen on the board: it needs firmware 0.4.0 or later loaded, then [bench.md](bench.md#a-light-on-a-fader) |
| 3. Connection and settings page | The app talks to a throwaway broker on the PC. A wrong password, a cut connection and a bad certificate each say what they are | Built 2026-12-22, and its tests pass. The house's broker has not been connected to |
| 4. Home Assistant: label, login, two automations | The app lists the labelled lights | Not done. Then the address, the login and the password go in on the Home Assistant page |
| 5. One light on one fader | The tests below pass, with numbers written here | Not done |

Steps 1 to 3 need nothing from Home Assistant.

### To measure with a real light

- Time from moving the lever to the light changing, and until the answer is
  back. This sets `Settle`.
- How far a lever reads from where it rests with a hand lying on it. This sets
  `WakeTravel`.
- Whether 5 commands a second is too many for a Zigbee bulb. Commands wait in
  one queue, so a slow or unreachable light holds up the others.
- Whether a slow fade in Home Assistant makes the lever creep or jump, and
  whether the motor can be heard.
- Whether `mqtt.publish` sends the list as JSON. Home Assistant can turn a
  rendered template into its own types on the way.
- What the once-a-minute run does to Home Assistant's logbook.

## To decide

- **An access list on the broker,** as a change of its own, after listing every
  login in use. Until then the `faderunner` login can reach every topic.
