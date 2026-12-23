<!-- Copyright (c) 2026 Legion Builds. SPDX-License-Identifier: LGPL-2.1-or-later -->
# Privacy policy

Reverie Viewer is a program on your computer. Its developers run no server for it: the viewer sends nothing to them, and they
receive nothing from it. It talks only to the grid you log into, to the sites whose music or video you allow, and to GitHub when you
ask it to or have said yes to checking for new versions.

## What goes to the grid you log into

- **When you choose a grid** (other than Second Life), the viewer asks that grid for its public grid information, and the logo,
  picture and news it names.
- **When you log in:** your account name; your password, sent as a hash (MD5), never as typed; the start location; the
  viewer's name ("Reverie Viewer") and version; your operating system's name and version; `mac`, a hash (MD5) of one of this
  computer's network card addresses; `id0`, a hashed device id; and the two-factor token or the grid's two-factor hash when
  the grid asks for one. These are the same fields the official Second Life viewer sends.
- **While you are logged in:** what any viewer sends to use the world: your movements, chat, messages, inventory and object
  requests, uploads you choose to make, and requests for textures, meshes, sounds, map tiles and other content.

## What Reverie keeps about where you have been

The **Places** window keeps a teleport history: each time you arrive by logging in or teleporting, the region's name, your position
in it, the grid's address and the date and time. It is a file on your computer, one for each account and login grid, in the
`places` folder of Reverie's settings folder (`%APPDATA%\ReverieViewer\places` on Windows). It keeps the newest 500 arrivals and is
not sent anywhere. **Places > History > Clear history** empties it.

## What goes to Linden Lab on Second Life

On Second Life, the grid is run by Linden Lab, so everything in the section above goes to Linden Lab, including the hashed
device ids (`mac` and `id0`).

The viewer also sends Linden Lab the **viewer statistics** the official viewer sends, as Linden Lab's Third-Party Viewer Policy
requires. They go to the region's `ViewerStats` capability when you arrive, every 5 minutes, and when you log out. They
are sent on Second Life only, never to other grids. They hold:

- how long the viewer has run and been in the foreground, frames per second, the viewer's version and language, the
  region's frame rate, how many avatars are in view, network ping, distance travelled, regions visited and memory use;
- this computer's memory, operating system, processor, address size and number of processor cores; `mac_address` and
  `serial_number`, which are the same two hashes the login sends as `mac` and `id0` (never a network card address itself);
  and the graphics card's name, maker and driver;
- how much was downloaded, network packet counts and failures, whether the inventory loaded, and your display-name settings;
- the id of your current session, which the grid gave the viewer at login.

Linden Lab's own privacy policy covers what it does with this.

## Anything else

- **Check for updates**, when you choose it from the menu, asks `api.github.com` for the project's latest release. The request
  names the viewer ("ReverieViewer") and carries no version, account, grid or device information. GitHub sees your IP address and
  the request.
- **Checking for new versions at start** is off unless you say yes. Reverie asks once, "Check for new versions when Reverie
  starts?", with No as the default; nothing is requested before you answer or after a No. With Yes, a start makes the same request
  as **Check for updates**, at most once a day by your computer's clock (also right after you first answer Yes). Nothing is
  downloaded or installed, and a request that fails says nothing. A newer release shows a notice with its version and a link that
  asks before your web browser opens it. Reverie keeps your answer and the time of the last request in its settings file.
  **Preferences > General > Check for new versions when Reverie starts** shows and changes your choice.
- **Links** (a grid's help, terms, sign-up or password page, a link in chat or a notecard, this policy) open in your web
  browser only when you click them.
- **Parcel music**, when a parcel names a music stream, you have music turned on and you answered Play for the stream's site:
  Reverie connects to the address the parcel names (any site its owner chooses) to play it. That site sees your IP address, the
  request and the name Reverie-Radio. Reverie asks once per site first, and the music button in the top bar turns it off.
- **Video**, on a parcel or an object, only with the video pack installed and after you answered Play for the video's site: Reverie
  connects to the address the parcel or object names, and to any further site you allow. Each such site sees your IP address and
  the request.
- **The video pack**, only when you choose **Download**: it comes from `github.com` and GitHub's download host, which see your IP
  address and the request.
- Nothing else. No analytics and no crash reports, and no check for new versions unless you said yes to it. Saved passwords and two-factor hashes stay on this
  computer, protected for your user account.
- **Add-ons you install yourself** can do more than Reverie itself does, including sending data elsewhere; this policy covers
  Reverie only, not add-ons.

## Support

Questions and problems: https://github.com/JohnLegionH/reverie-viewer/issues
