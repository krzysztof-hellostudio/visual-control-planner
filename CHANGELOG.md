# Changelog

## [1.5](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.5) — 2026-12-16

- **Xbox gamepad output** turns your controllers into one virtual Xbox 360 pad. VCP offers ViGEmBus setup if needed. Deactivate disconnects the virtual pad and leaves vJoy alone.
- **Migrate controls** lets you drag bindings between controller photos and choose the source and destination shift layers separately. **Reassign controllers across plans** updates Windows pairings when you replace a device.
- **vJoy** adds keyboard macros, a mode selector and POV directions in the Patch Bay. Classic X-Wing and TIE Fighter plans can use keyboard shortcuts when joystick slots run out.
- **Python scripts** can run across a plan or as steps in a route. VCP includes Python and supports a subset of Joystick Gremlin plugins. See [the scripting guide](docs/usage.md#python-scripts).
- **Input learning** shows direction cues on controller photos. Switch between dark and light themes in the lower left corner.

**Only run scripts you trust.** VCP asks before running Python. Scripts run with your Windows permissions and can change files. Shareable plans include script code and settings.

## [1.4](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.4) — 2026-12-13

- New plans and shareable copies use `.vbind`. VCP still opens `.vbind.json` files. Applying physical controller bindings keeps the assignments in the plan.
- Opening a plan shows its own assignments. Use **Binding location → Read and apply from binding file** to bring in existing game controls. Supported game saves can still update the open plan.
- **DCS World** allows Apply with the DCS Launcher open. Exit the simulator first. VCP checks the controller files after writing, handles rotated axes and avoids duplicate aircraft listings.
- **My Devices** remembers the selected stick base and panels for each grip. Switching library tabs drops hidden selections. MFG Crosswind toe brakes have reference inputs for offline planning.

**Upgrading a DCS plan** — Older versions could leave applied assignments only in DCS. On physical controllers, Apply clears plain bindings on learned controls left blank in the plan. Use **Read and apply from binding file → Fill in the blanks** first to keep existing assignments. Unlearned controls and modifier combinations stay untouched.

## [1.3](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.3) — 2026-12-13

- **Export to PDF** in the binding diagram puts each controller on its own page with all its views, numbered controls and assignments. The export includes every controller in plan order, even during a search.
- **Binding location → Read and apply from binding file** brings earlier game changes into a supported vJoy plan. Choose **Fill in the blanks** to keep existing assignments or **Overwrite all controls** to replace matched controls, including those cleared in the game. The game file stays unchanged.
- While your plan is open, VCP follows saved binding changes in more games, including supported custom games. It handles replacement files and newly created DCS controller folders. Use **Save plan** to keep changes in a vJoy plan.

## [1.2](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.2) — 2026-12-12

- Flight Simulator 2024 setup shows which General and Airplanes presets to select for each physical controller or vJoy and how to apply them across aircraft. VCP can create missing presets in Microsoft Store saves and keeps individual aircraft presets intact.
- VCP refreshes bindings when a supported game saves its controls. In vJoy mode, changes that match a single known control can update the open plan. Use **Save plan…** to keep them.
- Switch controllers from the photo strip in **Binding diagram…**. Related controls stay together on busy layouts. Click a number to highlight its assignment or hover to read the full label.
- The action list keeps your place when you switch inputs and dims incompatible actions. Supported VKB Gunfighter SCG layouts now identify the hardware Shift1 button even when it sends no separate Windows input.
- VCP finds more game installations and control profiles across launchers. When you use **Hide controllers**, VCP detects the game clients in your selected installation for HidHide.
- Auto-map respects the joystick button limits of Kerbal Space Program and the supported X-Wing and TIE Fighter editions.
- **Update available** opens the latest public release on GitHub.

## [1.1](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.1) — 2026-12-11

- Live vJoy remapping with virtual-device setup, HidHide controls, a patch bay, and input and output monitoring.
- Reorderable mapping steps, interactive response curves, axis splits and merges, thresholds, relative axes, and keyboard outputs.
- Auto-map sizes virtual devices and includes shifted inputs read from supported VKB controllers. Plans can reserve outputs before hardware is connected.
- New-plan setup, an expanded device library, controller readback for supported VKB and VIRPIL layouts, and physical input selection.
- Custom game action discovery and binding-file comparison, plus bundled planning catalogs for offline use.
- Binding support for Kerbal Space Program and supported Steam editions of X-Wing, TIE Fighter, X-Wing vs. TIE Fighter, and X-Wing Alliance.
- A single binding location control, manual **Apply to game**, and automatic updates for supported bindings during **Activate**.

## [1.0](https://github.com/thetrufflegouda/visual-control-planner/releases/tag/v1.0) — 2026-11-26

- Visual binding plans with a hardware library, input capture, live diagrams, and custom controller layouts.
- Shareable plans omit local paths and controller pairings. The app asks before using explicit network or Windows device paths from opened plans.
- The Device Library opens on All Devices with All manufacturers selected and loads previews as cards come into view.
- The binding diagram opens with every hardware view expanded, respects manual collapses during live edits, and shows saved routed actions and their timing.
- Native profile editing for supported games, including per-device DCS profiles and SWG Space keymaps.
- Profile exports recheck destination files before writing and roll back failed paired writes.
- Gremlin routing with vJoy button and axis auto-mapping, a patch bay, and hold or toggle shift modifiers.
- Combined Gremlin and game-profile export for Star Citizen, War Thunder, and SWG Space.
- Windows x64 portable package with a single executable, a `Support` folder, and the MIT license for VCP's code.
