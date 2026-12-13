# Building

## OS

* Linux or Windows (WSL is recommended)

## Dependencies

* [.NET 11](https://dotnet.microsoft.com/en-us/download/dotnet/11.0)
* [Aspire](https://aspire.dev/get-started/install-cli/)
* Java 21
* Docker

## Local Setup

1. If you have not cloned with submodules, make sure to run `git submodule update --init --recursive`
2. Obtain the resourcepack from [this URL](https://cdn.mceserv.net/availableresourcepack/resourcepacks/dba38e59-091a-4826-b76a-a08d7de5a9e2-1301b0c257a311678123b9e7325d0d6c61db3c35), using Wayback Machine
3. Replace the placeholder file inside `staticdata/resourcepacks/genoa/` with the downloaded file
4. Navigate to `src/Solace.AppHost`
5. Modify `appsettings.Development.json`
    * **Required**
    * Set `Shared/AcceptMinecraftEula` to `true`
    * Change `Shared/PublicEndpoints`. Replace `PC_ENDPOINT` with an IP or hostname. *(Note the PC must be able to reach itself through the endpoint, otherwise in-game sign in will fail.)*

    ```json
    "PublicEndpoints": {
        "WebPortal": "http://PC_ENDPOINT:5000",
        "Locator": "http://PC_ENDPOINT:8080",
        "AuthServer": "http://PC_ENDPOINT:8088",
        "ApiServer": "http://PC_ENDPOINT:8089",
        "Cdn": "http://PC_ENDPOINT:8090"
    }
    ```

    * Change `BuildplateLauncher/PublicEndpoint` to an IP or hostname, without protocol or port
6. Run `dotnet run`
7. The admin account email and password for web portal will be shown in the web portal logs. If forgotten, reset them by setting `WebPortal/AdminAccountPassword` in `appsettings.Development.json`

## Local Publishing

1. Push container images from the repo root:
   ```pwsh
   ./scripts/upload-docker-registry.ps1 -Username <your-username> -Tags @("v1.0.0", "latest") -DigestOutputDir ./digests
   ```
   *(Service definitions live in `scripts/images.json`.)*
2. Generate `docker-compose.yaml` from `src/Solace.AppHost`:
   ```bash
   aspire publish --output-path ./aspire-output -- --PostgresVolumeName="solace.prod-postgres-data"
   ```
3. Bake pinned image digests and defaults into `docker-compose.yaml` and generate `release.json`:
   ```bash
   dotnet scripts/prepare-compose.cs src/Solace.AppHost/aspire-output/docker-compose.yaml \
     --image-host ghcr.io/<your-username> \
     --digests ./digests \
     --staticdata-dir ./staticdata \
     --tag v1.0.0
   ```
4. Publish `Solace.Cli` (Native AOT) and `Solace.Db.Migrator` (self-contained trimmed) for your target RID:
   ```bash
   dotnet publish src/Solace.Cli/Solace.Cli.csproj -c Release -r linux-x64 /p:PublishAot=true -o ./aspire-output
   dotnet publish src/Solace.Db.Migrator/Solace.Db.Migrator.csproj -c Release -r linux-x64 --self-contained true /p:EFCoreCompileQueries=false /p:EFCorePrecompileQueries=false /p:EFPrecompileQueriesStage=None /p:EFScaffoldModelStage=None -o ./aspire-output/migrator
   ```
5. Export clean `staticdata/` (excluding local runtime files):
   ```bash
   mkdir -p ./aspire-output/staticdata
   git -C staticdata archive HEAD | tar -x -C ./aspire-output/staticdata
   ```
6. Run `./solace setup` and `./solace start` inside `aspire-output/`.
