# SPEC — LANMirror promo film

GOAL:    A home-network owner watching on a phone feels "my network has devices I can't name, and this
         app shows me all of them in seconds", and goes to the Microsoft Store to get it.
OUTPUT:  HyperFrames, 1920x1080 AND 1080x1920, 30 fps, silent (no music, no SFX — cut later).
TIME:    60 s x 30 fps = 1800 frames. No BPM (silence by request). 8 shots.
LANG:    Two renders per aspect: es (default) and en, driven by the root `lang` variable.

LOOK:    ground  #1A0D33 flat panel (never a void: it carries a 1 px hairline subnet grid in
                #D7BDFF at 7% opacity, 96 px cells landscape / 72 px vertical, plus a soft
                radial lift behind the hero only — no mesh, no glow orbs);
         ink     #F6F1FF (headlines), #B9A9E6 (secondary)
         accent  #D7BDFF — one focal element per shot only (a number, a rule, one word);
                 #6633BF solid planes only (reveal curtain, chips, CTA button).
         display Inter 900, 104 px landscape / 92 px vertical, tracking -0.03em, line-height 0.95
         body    Inter 400/700, 44 px landscape / 40 px vertical, tracking 0
         mono    Space Mono 700, 36 px — numbers and network tokens only (Mbps, MAC, IP, ms)
         medium  the product itself: real LANMirror screenshots as lifted objects, flat panel ground
         light   screenshot shadow: 0 26px 64px rgba(8,3,20,0.60), 1 px #D7BDFF hairline at 22%
                 on the top edge only; grain 3% (static, no animation); vignette 8% at the corners
         margins 96 px landscape; vertical keeps all copy inside x 120–888, y 288–1248

OBJECTS: LANMirror screenshot (dark UI, its own purple chrome, fictional demo data — never blank);
         app tile / logo mark (purple rounded square, white glyph) for reveal and CTA;
         a device row (icon + name + IP + MAC) as the unit of "discovery";
         the Microsoft Store badge (wordmark + glyph) on the end card only;
         network node graph (dots + hairline links) for the hook — decoration, never the hero.

MOTION:  enter  power4.out 14 frames (0.47 s), opacity + 24 px rise, no blur;
         camera power1.inOut over 90–150 frames, scale 1.00 -> 1.07 with <= 60 px drift (Ken Burns,
                applied to a wrapper so text on top never scales);
         move   power2.out 16 frames; secondary moves 60% of the distance, +6 frames;
         exit   power2.in 8 frames, opacity only;
         cut    hard cut between shots (0-frame), except shot 3 -> 4 which wipes on a 12-frame
                #6633BF plane;
         stagger children 4 frames; numbers count up over 18 frames (power2.out).

SHOTS:   1  f0–150    Hook: node graph fills the panel, "7 dispositivos en tu red. ¿Sabes cuáles
                      son?" lands at 0.4 s, app name NEVER shown. Reads: the question.
                      Hands off: the graph's links snap to a scan line.
         2  f150–420  Benefits, three lines, one at a time (f150 / f240 / f330): "Escanear a mano:
                      horas", "MACs ocultas: invisible", "IP pública: sin verificar" struck through,
                      then the payoff word lands in #D7BDFF. Reads: time saved, fewer blind spots.
         3  f420–570  Reveal: #6633BF plane wipes up in 12 frames, tile + "LANMirror" land
                      f430–470, hold to f560. Reads: the name, once.
         4  f570–870  Dashboard demo. Screenshot enters at f580, Ken Burns f600–870 (scale 1.07),
                      hero move = push to the traffic chart; subtitle "Estado en vivo de tu red"
                      at f610. Reads: live status.
         5  f870–1200 Devices demo. Screenshot enters f880, pans left->right f920–1140 across the
                      10 device rows; #D7BDFF rule highlights the "Private MAC" row at f1000 for
                      45 frames; subtitle "Cada dispositivo, con MACs ocultas" f1010.
                      Reads: every device, hidden MACs surfaced.
         6  f1200–1470 Speed + History. Speed-test screenshot f1210, push to "486.2 Mbps" f1250
                      (number counts up 18 frames); History screenshot replaces it f1350 with a
                      12-frame horizontal wipe; subtitle "Velocidad real, historial local" f1360.
                      Reads: real numbers, stored locally.
         7  f1470–1650 Recap: four chips land f1480–1540 — "100% local", "sin nube", "EN / ES",
                      "Windows 10+" — each 4-frame stagger, one hero move (the row settles).
                      Reads: why trust it.
         8  f1650–1800 CTA: tile + "Descárgalo en Microsoft Store" f1660, Store badge f1700,
                      URL holds f1710–1800. Reads: where to get it.

BANNED:  the dark void with floating small elements; glow, bloom, neon, lens flares, orbs,
         particles; purple/blue MESH gradients and glass cards (brand purple is allowed only as a
         flat plane or a hairline); everything centred in every shot; everything fading in at once;
         elements sliding up while they are read; drifting titles after landing; corner brackets,
         HUD frames, "01/02" numbering, pill chips; three cards in a row; a title over a dimmed
         screenshot (screenshots are never dimmed, blurred or graded); the logo docked in a corner
         for the whole film; Ken Burns on text; any invented UI (only real screenshots); a blank or
         empty app screen; stretched or squeezed screenshots at either aspect.

QA:      f10   hook reads, no app name, node graph visible, nothing centered-in-void
         f300  benefit line 2 fully legible, strike-through on the old way
         f500  reveal plane flat #6633BF, tile crisp, name centred ONCE
         f750  dashboard screenshot sharp (text must be readable), subtitle inside safe band
         f1050 "Private MAC" row highlighted, subtitle clear of the highlight
         f1400 history screenshot shown, no blank frames between demos
         f1560 four chips, none clipped, none in a card grid
         f1780 Store badge + URL legible, inside title-safe at both aspects
         every vertical frame: all copy inside x 120–888, y 288–1248; captions bottom edge >= 672 px
         from the bottom.
