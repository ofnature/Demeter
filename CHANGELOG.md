# Changelog

<!-- LATEST-START -->
## v0.1.27 — 2026-12-28

- An item that is not gathered at all (a monster drop, say) no longer logs a warning each time another plugin asks about it

## v0.1.26 — 2026-12-25

- Landing at a node whose descent stalls after stepping off its rock tries other floors beside it (up to three) instead of giving up after one. Seen at Koppranickel Sand in The Peaks: the landing failed every time from the same spot
- A node that cannot be landed at or reached twice in a row is left for two minutes, so the stops after it go to other nodes. Before, every stop flew back to it for fourteen minutes and the item was given up

## v0.1.25 — 2026-12-25

- Bait a fish needs and you do not have is bought first, from the gil merchant easiest to reach: for the gather lists, and for Hephaestus's and Odysseus's requests. When it runs out while fishing, Demeter puts the rod away, buys more and goes back. "Buy bait" in Settings (on by default); "Gil to keep" beside it (20,000) is never spent
- A fish whose bait you do not have and cannot buy is skipped with the reason, instead of stopping at the water's edge
- Bait is not looked for at a merchant whose shop opens only after a quest you have not done
- A change of class that the game dropped is asked for again. Right after a repair it was asked for once, never happened, and the item was given up
- The right bait goes on before the first cast at a hole. With none on, the game refused the cast and the spot was blamed for it

## v0.1.24 — 2026-12-18

- Ocean Fishing, in a spectral current: Double or Triple Hook goes only on a bite whose likely fish (from the bait, the tug, the time of day and recorded bite times) is worth 150 or more points more multi-hooked, and never on Spectral or Intuition fish
- At each stop, until a spectral current comes, the bait of that stop's Spectral fish is on the line
- A cordial is used before a cast when GP is short of a Triple Hook (once Double Hook is learned)
- On the Indigo boat, Identical Cast follows a fish worth multi-hooking, keeping GP for the hook
- Dryskthota's route menu could reopen still showing the old entries and stall the sign-up; only a fresh conversation now counts as a new menu
- The edge tab's pop-out shows the mode sidebar and its panel again (they collapsed to nothing)
## v0.1.23 — 2026-12-06

- The sign-up at Dryskthota goes through. Her menu was read before its entries had loaded, and again while it still showed the entries just picked from, and the sign-up gave up ("Dryskthota asked something unexpected"). A menu is now waited out until it loads, and after a pick until it goes or changes; a pick that does not take is pressed again
- Aboard, the character walks to the rail at the start of each stop, before the first cast, when it is not already there. It used to walk only after a cast was refused, and so fished from wherever it boarded
- A first cast refused while standing at the rail is the stop still opening (the game takes no casts for its first few seconds): it is tried again every three seconds, without asking you to stand at the rail
- On boarding before the route is set, the log no longer reads "aboard  —"
## v0.1.22 — 2026-12-06

- Ocean Fishing: "Queue for the next boat" on the Ocean Fishing tab books one voyage. When its sign-up opens, Demeter makes up the bait, goes to Dryskthota on the Limsa Lominsa Lower Decks as a Fisher, registers for the chosen route and commences the Duty Finder's pop. The queue is kept through a reload and lets go once boarded, stopped, or when the window closes without it
- Bait before boarding: Ragworm, Krill and Plump Worm are each made up to the stock set on the tab (50 by default), first out of the chocobo saddlebag, then bought from the Merchant & Mender beside Dryskthota. A free trial character carries Versatile Lures instead, up to the lure stock. With no bait at all it does not sign up
- Aboard, the voyage is fished by Demeter itself, on the Ocean Fishing tab, with nothing to press: each stop with the held bait worth the most points there at that time of day, changing bait when a spectral current starts or ends. GP is kept for the spectral current, where every bite is Triple Hooked (or Double) while it lasts; the log says why when it cannot be
- When a stop's first cast will not go in, the character walks to the rail and casts again (the Indigo boat; on the Ruby boat it asks for the rail)
- A sell list: every fish a voyage or Hole Fishing lands is written down, per character. "Sell the catch" sells only those, to the Merchant & Mender on the Limsa Lominsa docks, never more than the list or the bag holds and never past the gil cap (300,000 on a free trial). A spectral current's fish are kept back and desynthesized instead, for the haloed sacks
- After a voyage the catch is sold and desynthesized by itself, and then the character goes where "Afterwards" says
## v0.1.21 — 2026-12-06

- Hole Fishing: a new tab that fishes one hole dry, for experience while levelling. Pick a hole at or under your Fisher level; the run goes there, puts on the best bait for it (what its fish are caught with, then what has bitten there before), and fishes every stand point in turn until the fish sense something amiss at the last one. Running out of a bait switches to the next one held
- Survival manuals are read before fishing and kept up: the Squadron manual whenever it has worn off, the Revised and Commercial ones once each eighteen hours (they show no status, so Demeter remembers when it read one, per character)
- The Versatile Lure is a fallback, used when no better bait is held. A free trial character uses it first instead, since it is lost only when a hook fails
- Versatile Lures are bought when needed: from the Merchant & Mender on the Limsa Lominsa Lower Decks, only as many as the gil pays for, up to the stock set on the tab (20 by default). A free trial character tops up below five; any other buys only when it holds no bait for the hole at all
- Bait for the hole and Versatile Lures are taken out of the chocobo saddlebag first, when the game remembers some there
- "/demeter record" writes down what the game shows and sends while you click through something by hand, into the recordings folder beside Demeter's settings. Again to stop
- Luck of the Mountaineer (or of the Pioneer) is not pressed for a hidden item on a node whose eight rows are already full: another hidden item, such as a timeworn map, can take the row, and the 200 GP went for nothing

## v0.1.20 — 2026-12-05

- A node is not asked for in the hop off a mount that has just landed. The game refuses it ("Unable to execute command while jumping") but raises no jumping flag for that hop, so the v0.1.15 check never saw it; the ask now waits a second and a half after the mount comes off
- Right beside a node, a click that comes to nothing is made once more four seconds later. It used to wait out twelve seconds and move on, and the very next click opened the node: 88 times in 1,331 openings

## v0.1.19 — 2026-12-05

- A hidden item is looked for at every spot of its node, not one. The game names one spot of the six at Gorgagne Holding for Mythrite Ore, and the item shows at all of them; the run went to that one spot, found it away half the time and gave the item up within seconds
- A mount that comes to rest on the node's own spot and will not come down steps off to a floor two or three yalms beside it, still in reach, and lands there. It used to keep pressing dismount where it was: eighteen times in an afternoon, five of them given up after thirty seconds, and once a timed node lost a minute and a half

## v0.1.18 — 2026-12-05

- Hidden items are gathered. Mythrite Ore at Gorgagne Holding only sometimes shows on its node; when it does not, Luck of the Mountaineer (or of the Pioneer, for a Botanist's item) is pressed once, before anything is gathered, to bring it out. The run used to spend the node on its other ores, go round its one spot twice and give the item up. When the item is already showing no GP is spent; when Luck is not learned or the GP is short, the log says so

## v0.1.17 — 2026-11-29

- When the fish sense something amiss, fishing a hole moves to another of its stand points and carries on: the cast in hand is let finish, the line comes in, and the new spot is proven with a test cast. It used to keep casting where nothing more would bite. With no other stand point left, the run ends and says so

## v0.1.16 — 2026-11-29

- A timed item waits for its next window on a node this character can see. A window on a node above its level read as up, the run could not start on it and dropped the item, so a gather list of clusters ended ("Done — 0 of 4") with the next workable window minutes away: five times in an afternoon
- A timed node worked for one item is not walked again in the same window for another item it carries. Mor Dhona's node carries all six clusters; once one had it, each of the others walked its three spots finding nothing, and each such window counted towards giving up on the item
- When a node opens without the item it was gone to for, the log says what the node holds, once per node

## v0.1.15 — 2026-11-29

- A node is not asked for while the character is still in the hop off the mount. The game refused it ("Unable to execute command while jumping") though the ask read as accepted, and with one ask per visit the run waited twelve seconds, left, and came straight back: 73 times in a night, and a one-spot timed node (Earth Cluster) lost its whole window that way
- Truth of Mountains or Truth of Forests, and the mount for a ride on the ground, are not pressed mid-jump either ("can't use this while jumping")

## v0.1.14 — 2026-11-28

- A character still in the air beside a node is always landed by the travel code, which flies to a floor beside the node when the descent will not come down. After a spot was given up mid-hover, each next stop only pressed dismount for twelve seconds and moved on, and the character hung over the node until it was dismounted by hand
- A descent that will not land, with the only floor right below, keeps asking to get off instead of flying to the spot it is already at
- A flight left hovering beside its point with no headway for three seconds is stopped and landed from there, rather than waited on for up to three minutes
- The log says when the game refuses a dismount (or another general action), with the game's reason, at most once every ten seconds

## v0.1.13 — 2026-11-26

- A gear repair that fails (no dark matter, or the crafter level too low) is not tried again for the rest of the list run: the run says so and carries on gathering. It used to start the repair again at once, every eight seconds, and never gather

## v0.1.12 — 2026-11-26

- A node the game refuses as out of reach is walked right up to and asked once more. The moment of gather action the game plays before refusing was taken for the node's window, so the refusal looked like a spent node coming back (Revisit) and was reopened from the same spot, 3y off, about once a second for up to seven minutes (Mythril Ore in Southern Thanalan)
- A node that does not open at all from where the walk stopped gets the same: walked right up to and asked once more before the run moves to the next spot

## v0.1.11 — 2026-11-23

- A gather list run that Demeter unloading cut off (a plugin update, a reload, or the game closing) is picked up again once the same character is back and free, within ten minutes. One another plugin asked for, or one asked to stop after its node, is not. Updating to this version is the last update that still stops a run
- The log says when a list run starts, which lists and from where, and once what it is waiting for and how long
- The log has a line whenever a timed item on any list has its node come up, with what Demeter is doing then (running, waiting, fishing, or not running)

## v0.1.10 — 2026-11-23

- A node is gathered out before it is left. Once enough is in the bag, a timed node goes on giving its item to the end (then its Dark Matter Cluster, crystals or anything else on it); an ordinary node's remaining gathers go on its best cluster, crystal or shard row, or on the item where it has none; a collectable node is worked until its integrity is spent. A timed node left with gathers on it stopped behind the game's "leave this node?" prompt
- That prompt, when a run is stopped mid-node, is answered: the box beside Yes is ticked and Yes pressed
- A gather for a class with no gearset makes one: the class's best tool from the Armoury Chest or the bags is put on, the game's Recommended Gear is put on with it, and that is saved as a new gearset (Miner, Botanist and Fisher). With no tool, no free gearset slot, or the game refusing, the run stops and says which

## v0.1.9 — 2026-11-22

- A node counts as showing from four levels below its own: a Botanist 52 works Rainbow Cotton Boll's level 55 nodes, which v0.1.8 locked until 55. A Botanist 49 still does not see them
- Items whose nodes wait on a folklore tome (the legendary nodes, 116 items) or a quest (the Rarefied collectables on "Inscrutable Tastes", and the Oddly Specific, Oddly Delicate and Connoisseur's items on theirs) are locked in the gather lists until the tome is read or the quest done, and the lock says which
- Fish lock the same way: the 296 that bite only once their region's Tome of Ichthyological Folklore is read, and any fish whose holes are all above the Fisher's level

## v0.1.8 — 2026-11-22

- An item whose nodes are all above the gatherer's level is locked in the gather lists: a lock in place of its dot, the name greyed, and on hover what it needs ("needs Botanist 55; this character is Botanist 49"). A run skips it, timed or not, and it unlocks by itself at that level. Nodes above your level do not show, so Rainbow Cotton Boll had a Botanist 49 going round Twinpools finding nothing
- A request from another plugin for such an item is turned down with the same reason instead of setting off

## v0.1.7 — 2026-11-22

- The Gather lists window can be minimized to an edge tab of its own, beside Demeter's: point at it to pop the lists out, click to pin, drag it to any edge, right-click to get the window back. Each tab keeps its own spot. "Add to Demeter" from a right-click menu leaves the lists in the tab when they live there

## v0.1.6 — 2026-11-22

- Timed nodes are farmed window after window until the target is reached: only windows in a row that give nothing count toward giving up, where every window counted and the run stopped after the third
- An item only timed nodes give is waited for in its real windows. Leftover rows in the game data with no zone added windows of their own, so Coerthan Tea Leaves, the clusters, Adamantite Ore, Old World Fig and Chysahl Greens were gone for when no node was up, found nowhere, and skipped
- Truth of Forests or Truth of Mountains is put on before a gather sets off, when it is learned and off (changing class takes it off): without it a timed node never shows. If it will not go on, the log says so and the gather carries on
- A timed node is worked with Blessed Harvest II or King's Yield II (or the first rank, as GP and levels allow), once a node, before its first gather
- Shards, crystals and clusters are gathered with The Twelve's Bounty on every gather the GP pays for, and The Giving Land whenever its recast is up (level 74); the two stack

## v0.1.5 — 2026-11-21

- Right-clicking a gatherable item in the inventory or the crafting log (a recipe's result or one of its materials) offers "Add to Demeter: (the list on screen)" and "Add to new Demeter list", which makes a list named after the item. The Gather lists window opens on the list changed. Items no node or fishing hole gives are not offered
- The main window has a list of modes down its left side: Gathering, as it was, and Ocean Fishing
- Ocean Fishing, first part: the panel counts down to the next sign-up and says when the boat leaves in your time, keeps the route (Indigo from Limsa; Ruby from Kugane once its aetheryte is attuned) and where to go afterwards, and shows the voyage under way: route, stop, what the boat is doing, and the spectral current. It says when Fisher or the quest "All the Fish in the Sea" is missing. Signing up and fishing the voyage are not in yet
- "Return" as the Afterwards choice now answers the game's "Return to your home point?" itself, instead of leaving the window up. Stop cancels it

## v0.1.4 — 2026-11-15

- An item is gathered in a zone this character can work: high enough for its nodes, with an aetheryte attuned to get there. Ice Crystal went to Yak T'el for its many spots, on a level 50 character with no way in, instead of the South Shroud
- When Ariadne finds no way to any spot in a zone, the gather moves to the next zone that has the item rather than stopping, and passes that zone over for the rest of the session
- The log names zones as well as numbering them: "territory 1189 (Yak T'el)"

## v0.1.3 — 2026-11-15

- A node the game opens and shuts again at once (stood just too far for it) is no longer taken for a Revisit and asked again every second: Demeter walks right up to it and asks once more, and if it still shuts, leaves it two minutes and goes on to the next

## v0.1.2 — 2026-11-15

- A long gather no longer stops part way with "worked all stops twice without filling the bag": only visits that add nothing count toward that limit, so a 400-count list keeps going while the nodes keep giving
- When Ariadne finds no way to any of an item's spots in a zone, the run stops after one lap and says so (Ariadne's mesh for the zone, not the nodes) instead of trying every spot twice

## v0.1.1 — 2026-11-15

- A log button in the main window's top row opens demeter.log's folder with the file selected, ready to send
- A node Ariadne cannot get within reach of (on a rock, above a lip) is tried from where it stopped instead of walked at for three minutes; one that will not open from there is set aside for the rest of the run and the next node gone for. A circuit stop Ariadne cannot quite reach counts as reached
- Cosmic missions fished the way a Gold Star was fished by hand: the GP spent on a mission comes back when it is complete, so once a mission's prize fish is known, Prize Catch goes on before every cast — never out of the GP an Identical Cast would need — with Big-game Fishing on top at two Angler's Art stacks. A mission whose first cast will not go in gets Collect turned on and one more cast; when that works the mission is remembered (and shipped) as needing Collect, and it goes on before the first cast from then on. Each special action is pressed at most once a cast, so one the game refuses holds nothing up

## v0.1.0 — 2026-11-14

### Gathering, moved out of Odysseus
- Demeter is Odysseus's gatherer as a plugin of its own. It has the same node runner, collectable rotation, timed-node windows, gather lists, presets, self-repair and "Afterwards" home trip. Your gather lists and settings are brought over from Odysseus's config on first load
- Travel: a Lifestream teleport to the attuned aetheryte nearest the node, then Ariadne takes it there, flying where the zone's currents are done. A city district with no crystal of its own (Limsa's Upper Decks, the halves of Gridania, Ul'dah's steps) is reached through the city's crystal and a Lifestream aethernet hop. Demeter lands to work the node and waits out a fight Daedalus is having. Ariadne is required; vnavmesh is not used
- An edge tab, stacked with Daedalus's, Charon's and Odysseus's
- Abilities: Demeter never presses a gathering action the character has not learned, and "What's missing" lists every Miner, Botanist and Fisher action still to learn with its level and unlocking quest (collectables need "Inscrutable Tastes")
- Fishing, first part: `/demeter fish` looks any fish up — the bait and mooch road, hookset and tug, predators, weather, time — and counts down to its next window at every hole that has it. The data is GatherBuddy Reborn's (2,616 fish), checked against the game and the fish tracker
- Fishing, second part: "Go there" on any hole in the Fish window puts Fisher on, travels there (Lifestream, then Ariadne), stands where people actually fished from (GatherBuddy Reborn's recorded stand points, most used first), faces the water and makes a test cast — reeled straight back in. A point that does not work is remembered and skipped from then on; one that works is tried first next time. Only a point Demeter reached the zone for and still could not stand on or cast from counts against it; a trip that could not get into the zone at all marks nothing (marks left by the earlier behaviour are cleared once)
- Fishing, third part: "Fish" on any hole catches as many of a fish as you ask. It puts the bait from the fish data on, casts, judges every bite by when it came and how it tugged against what bites there (GatherBuddy Reborn's recorded bite times), hooks what it wants and lets the rest go, moochs along the road to the target, catches the predators first when the fish needs Fisher's Intuition, and stops at the count or when the fish's window closes. Only learned actions are used. The cast that proves the stand point is kept as the first cast when the right bait is on. A wanted fish never recorded biting that bait at that hole gets every bite with its tug. The Fish window shows the bait on the line and how many are left
- Fish on the gather lists: add a fish like any item. Weather- and time-bound fish wait their window while the rest is gathered, and a fish whose window opens is gone for straight away. The best hole is chosen for you: in reach of your Fisher level, open now if any is, the most-fished otherwise
- Collectable fish: Collect goes on for a collectable ask, and each catch is kept only at the collectability asked for — so Odysseus's custom-delivery fish, and Hephaestus's and Odysseus's quest fish, are fished through the same gates as gathered items
- IPC for other plugins: `Demeter.Gather.*` for a caller's own named list (Hephaestus) and `Demeter.Item.*` for one item (Odysseus), plus `Demeter.IsBusy` for Daedalus. `Demeter.Gather.SetList` is new: it hands a list over without starting it
- Fishing where you stand, for Cosmic Exploration: "Fish here" in the Fish window, and `Demeter.Fish.CanFishHere`, `Start`, `Stop` and `GetStatusJson` for Selene (IPC version 3). It fishes with the bait that is on — a Cosmic mission's own, read where the game keeps it, counted in the Cosmopouch — and never changes it. Every bite is hooked unless the caller names the fish it wants. It ends at the caller's stop (after the cast in hand), a cast or time budget, the bait running out, or "the fish sense something amiss", each with its own code, and a first cast that does not go in says there is no water there. Each hook, cast and pause waits a time drawn fresh from a seeded range, with a longer breather every so many casts. The Fish window's bait readout counts the Cosmopouch too
- Cosmic points and GP: the points each fish earns on each mission are read from the game's "You earn a score of N" and kept in a table (a Debug build records them to `fish-scores.json`; a release ships the table). After landing a mission's prize fish — at least half the best known average — fishing here uses Identical Cast, then Triple Hook (or Double Hook) on its bite, as far as GP goes, and Thaliak's Favor at three Angler's Art stacks; with too little GP it fishes on with a plain Hook. Only learned actions. "All stellar mission objectives complete!" ends the session cleanly (code `missionComplete`) instead of as a cast that would not go in. The Fish window shows GP, how long until it is full, and the session's points; the status JSON carries points, mission and GP
- Missions scored by their largest fish ("Your score has changed to N"): every catch's length is kept per fish and mission, with what an ilm is worth (100 points on Botanifish Research). A bite whose tug only fish never landed longer than the score already stands is let go — the mission's biggest fish is always hooked — and after landing the biggest comes Identical Cast and Prize Catch, with no Double or Triple Hook. The Fish window shows the mission's score as the game keeps it
- `Demeter.Fish.StandAt` (IPC version 4): walk to the first of a caller's points that can be reached, in the current zone, and face the water — Ariadne and feet on the ground, never a teleport, no test cast, nothing remembered. Short ways are walked; a far one may be ridden or flown. The status JSON says `standing`, `stood` or `faulted` (`cannotReach`). The Fish window's "Mark spot" and "Stand at mark" try it by hand
- `Demeter.RequestStopAfterRun` (IPC version 2): finish the node or cast in hand, then stop and stay stopped, for a plugin about to move the character (Argus's unattended resend). `Demeter.IsBusy` now also covers a trip home about to be sent

<!-- LATEST-END -->
