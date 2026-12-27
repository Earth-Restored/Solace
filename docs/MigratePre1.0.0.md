# Migrate Data from a 0.X.X Version

## Desktop / Server (CLI)

1. Make sure your old installation is at least on version `0.0.7`.
2. Stop the old version if it is currently running.
3. Initialize the new database (skip if you have already run the new version at least once):
   * Run `./solace setup` (or `solace.exe setup` on Windows).
   * Run `./solace start` and wait for services to initialize.
   * Run `./solace stop`.
4. Run `./solace migrate` (or select **Tools & Maintenance** -> **Migrate Pre-1.0 Data** from the `./solace` interactive menu) and enter the path to your old installation when prompted.
5. Manually recreate and reassign any custom roles you created previously.

## Android (Termux -> Solace Server App)

1. Make sure your old Termux installation is at least on version `0.0.7` and stop the old server.
2. In **Termux**, make sure storage access and `zip` are available:

   ```bash
   termux-setup-storage
   pkg install -y zip
   ```

3. Run the export script directly in **Termux** to pack your old SQLite databases and object store into `Downloads/solace-v0-backup.zip`:

   ```bash
   curl -fsSL https://raw.githubusercontent.com/Earth-Restored/Solace/main/scripts/export-termux-v0-backup.sh | bash
   ```

   *(If your old installation is in a custom location, pass the path explicitly: `curl -fsSL https://raw.githubusercontent.com/Earth-Restored/Solace/main/scripts/export-termux-v0-backup.sh | bash -s -- /path/to/Solace`.)*
4. Install and open the **Solace Server** Android app, complete initial setup, and tap **Start Server** (wait until the status shows **Running**).
5. Tap **⋮ --> Settings --> Data Migration --> Import < 1.0.0 Backup (.zip)** and select `solace-v0-backup.zip` from **Downloads**.
6. Wait for migration to finish, restart the server if needed, and manually recreate and reassign any custom roles you created previously.
