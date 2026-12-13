# Migrate Data from a 0.X.X Version

1. Make sure your old installation is at least on version `0.0.7`.
2. Stop the old version if it is currently running.
3. Initialize the new database (skip if you have already run the new version at least once):
   * Run `./solace setup` (or `solace.exe setup` on Windows).
   * Run `./solace start` and wait for services to initialize.
   * Run `./solace stop`.
4. Run `./solace migrate` (or select **Migrate Pre-1.0 Data** from the `./solace` interactive menu) and enter the path to your old installation when prompted.
5. Manually recreate and reassign any custom roles you created previously.
