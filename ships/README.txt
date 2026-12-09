Optional ship pictures for the full-screen dashboard
====================================================

Put a picture here to replace the drawn silhouette in the middle of the screen.
SC Mini looks for these names, first match wins (.png, .jpg or .bmp):

  1. the full ship class, e.g. AEGS_Gladius.png
  2. the ship's display name (ship), e.g. Gladius.png
  3. shorter prefixes of the class, e.g. DRAK_Cutlass.png for every Cutlass
     variant, or AEGS.png for every Aegis ship

Best results: a transparent PNG, seen from above, nose pointing up.
It is scaled to fit a 92 x 116 pixel box in the shield ring.

Without a picture for the exact ship, SC Mini uses the picture for the kind
of vehicle. Which kind a ship is comes from ship-kinds.json: all 311 ships and
vehicles of the game (class name and display name, from the Star Citizen Wiki
API), each mapped to one of the 18 pictures below. Variants not in the list are
found by their base class (AEGS_Gladius_Pirate -> AEGS_Gladius). After a patch
with new ships, update the list with

  pwsh -File ships\update-ship-kinds.ps1

Ships the list does not know are guessed from their name (ShipImages.cs, Keywords).

  _fighter.png    Gladius, Arrow, Talon, Avenger Stalker, P-52/P-72, Fury, Razor, Wolf, ...
  _heavy.png      Hornet, Lightning, Vanguard Warden, Scorpius, Hurricane, Ares, Sabre, ...
  _starter.png    Aurora, Mustang, 100i, Cutter, Intrepid, Nomad, Reliant Kore
  _freighter.png  Freelancer, Cutlass Black, Constellation Andromeda/Taurus, Spirit, MSR, RAFT, Zeus CL, ...
  _large.png      Caterpillar, C2/M2 Hercules, Starfarer, Starlancer, Hammerhead, Galaxy, Perseus, ...
  _capital.png    Idris, Javelin, Polaris, Liberator
  _explorer.png   300i/400i/600i, 85X, 890 Jump, Carrack, Constellation Aquila/Phoenix, Corsair, ...
  _medical.png    Apollo, Cutlass Red, Terrapin Medic, C8R Pisces Rescue
  _dropship.png   Valkyrie, Redeemer, Prowler, Cutlass Steel, Vanguard Hoplite, Asgard, Paladin
  _bomber.png     Eclipse, Retaliator, Vanguard Harbinger, Gladiator, A2 Hercules, A1 Spirit
  _mining.png     Prospector, MOLE, Golem, Arrastra, Orion
  _salvage.png    Vulture, Reclaimer, Fortune, Salvation, MOTH
  _hull.png       Hull A-E
  _xian.png       Xi'an ("Hyun"): Hyun, Khartu-al, San'tok.yai, Syulen, Railen, Tyilui
  _vanduul.png    Vanduul: Glaive, Blade, Scythe, Mauler
  _bike.png       Nox, Dragonfly, Pulse, X1, HoverQuad
  _tank.png       Nova, Storm, Ballista, Centurion, Cyclone AA/MT/TR, MDC
  _ground.png     every other ground vehicle (Cyclone, Ursa, ROC, STV, Spartan, ATLS, ...)

These pictures are generated; edit or replace them freely. A picture for the
exact ship always wins. If a kind picture is missing too, a simple outline is drawn.

Pictures are read once per ship and cached; restart SC Mini after adding one.
