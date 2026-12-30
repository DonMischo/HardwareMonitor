# Security

Hardware monitor runs with admin rights once it is installed, because Windows only gives those programs access to the
sensors. That makes some parts worth a closer look:

* The start with Windows is a scheduled task with highest privileges. The app only creates it when it runs from
  Program Files, where other programs cannot replace it without admin rights.
* Low-level access goes through the separately installed driver [PawnIO](https://pawnio.eu). Nothing here ships a driver.
* The app writes to the board only to set fans, and only on the chip NCT6798D.
* The app does not contact any server.

Found a vulnerability, for example a way to gain admin rights through the app? Please report it privately through
"Report a vulnerability" on the repository's Security tab instead of a public issue. Only the latest version is supported.
