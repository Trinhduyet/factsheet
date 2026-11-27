import { spawn } from "node:child_process";
import { pbkdf2Sync, randomBytes } from "node:crypto";
import { once } from "node:events";
import { access, copyFile, mkdir, mkdtemp, realpath, rm, stat } from "node:fs/promises";
import { join } from "node:path";
import { setTimeout } from "node:timers/promises";
import { fileURLToPath } from "node:url";

const runtimePath = fileURLToPath(new URL("../../.runtime/", import.meta.url));
const projectDirectory = fileURLToPath(new URL("../../src/Factsheet.Web/", import.meta.url));
const configuration = process.env.FACTSHEET_E2E_CONFIGURATION ?? "Debug";
if (!/^(Debug|Release)$/.test(configuration)) throw new Error("FACTSHEET_E2E_CONFIGURATION must be Debug or Release.");
const output = join(projectDirectory, "bin", configuration, "net10.0");
const appPath = join(output, "Factsheet.Web.dll");
await Promise.all([access(appPath), access(join(output, "wwwroot", "index.html"))]).catch(() => {
  throw new Error(`Run yarn build in ClientApp and dotnet build -c ${configuration} at the repository root before yarn test:e2e.`);
});
await mkdir(runtimePath, { recursive: true });
const runtimeRoot = await realpath(runtimePath);
const dataRoot = await mkdtemp(join(runtimeRoot, "phase08-e2e-data-"));
const highchartsAsset = process.env.FACTSHEET_HIGHCHARTS_ASSET;
if (highchartsAsset) {
  const assetStat = await stat(highchartsAsset);
  if (!assetStat.isFile() || assetStat.size > 1_000_000) {
    throw new Error("The self-hosted Highcharts asset must be a file no larger than 1 MB.");
  }
  await mkdir(join(dataRoot, "assets"));
  await copyFile(highchartsAsset, join(dataRoot, "assets", "highcharts.js"));
}

const password = randomBytes(24).toString("base64");
const salt = randomBytes(16);
const digest = pbkdf2Sync(password, salt, 600_000, 32, "sha256");
const passwordHash = `v1:${salt.toString("base64")}:${digest.toString("base64")}`;
const hostEnv = Object.fromEntries(Object.entries(process.env).filter(([key]) =>
  !/^(ManagementAuth|Storage|GraphQL|FactsheetRuntime|ASPNETCORE|DOTNET_ENVIRONMENT|OPENROUTER)/i.test(key),
));
const host = spawn("dotnet", [appPath], {
  cwd: projectDirectory,
  windowsHide: true,
  env: {
    ...hostEnv,
    ASPNETCORE_ENVIRONMENT: "Development",
    ASPNETCORE_URLS: "http://127.0.0.1:0",
    Storage__RootPath: dataRoot,
    Logging__LogLevel__Microsoft_Hosting_Lifetime: "Information",
    ManagementAuth__AllowInsecureLoopback: "true",
    ManagementAuth__Accounts__0__UserName: "poc-admin",
    ManagementAuth__Accounts__0__PasswordHash: passwordHash,
    ManagementAuth__Accounts__0__IsAdmin: "true",
    ManagementAuth__Accounts__1__UserName: "poc-editor",
    ManagementAuth__Accounts__1__PasswordHash: passwordHash,
    ManagementAuth__Accounts__1__CompanyCodes__0: "POC-ADA",
  },
});

let diagnostics = "";
const exited = new Promise(resolve => {
  host.once("error", error => resolve(error));
  host.once("close", code => resolve(new Error(`Factsheet stopped with status ${code}.`)));
});
host.stderr.on("data", data => { diagnostics = (diagnostics + data).slice(-4000); });
host.stdout.on("data", data => { diagnostics = (diagnostics + data).slice(-4000); });
let testProcess;
const stop = () => {
  testProcess?.kill();
  host.kill();
};
process.once("SIGINT", stop);
process.once("SIGTERM", stop);

try {
  let baseURL;
  for (let i = 0; i < 200; i++) {
    baseURL = diagnostics.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
    if (baseURL) break;
    const error = await Promise.race([exited, setTimeout(100)]);
    if (error) throw error;
  }
  if (!baseURL) throw new Error("Factsheet did not open its isolated loopback port.");

  const playwrightCli = fileURLToPath(import.meta.resolve("@playwright/test/cli"));
  testProcess = spawn(process.execPath, [playwrightCli, "test", ...process.argv.slice(2)], {
    stdio: "inherit",
    windowsHide: true,
    env: { ...hostEnv, FACTSHEET_E2E_BASE_URL: baseURL, FACTSHEET_E2E_PASSWORD: password },
  });
  const [exitCode] = await once(testProcess, "exit");
  process.exitCode = exitCode ?? 1;
} catch (error) {
  console.error(error);
  console.error(diagnostics);
  process.exitCode = 1;
} finally {
  stop();
  await exited;
  await rm(dataRoot, { recursive: true, force: true });
  process.removeListener("SIGINT", stop);
  process.removeListener("SIGTERM", stop);
}
