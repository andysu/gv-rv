#!/usr/bin/env bash
# Checks the macOS self-update of gv-rv.Core (UpdateInstaller) on a Mac without publishing anything:
# builds a small test program as an "old" and a "new" .app, packs the new one into a .dmg and lets the old one
# replace itself with the same code the applications use. The applications themselves are not built or changed.
#
# Usage: packaging/macos/test-update.sh            (work directory: a new temporary directory)
#        WORK_DIR=/path packaging/macos/test-update.sh
# Needs: .NET SDK, hdiutil, codesign (all present on a Mac with the .NET SDK).
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "This check runs on macOS only." >&2
  exit 1
fi

case "$(uname -m)" in
  arm64) RID="osx-arm64"; TARGET="MacOsArm64" ;;
  *) RID="osx-x64"; TARGET="MacOsX64" ;;
esac

WORK_DIR="${WORK_DIR:-$(mktemp -d "${TMPDIR:-/tmp}/gv-rv-update-test.XXXXXX")}"
SRC="$WORK_DIR/src"
APPS="$WORK_DIR/Apps dir's"   # space and apostrophe on purpose: the paths must survive quoting
DOWNLOADS="$WORK_DIR/downloads"
LOG="$APPS/updtest.log"       # the program writes next to its .app (open does not pass the environment)
mkdir -p "$SRC" "$APPS" "$DOWNLOADS"

cat > "$SRC/updtest.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>updtest</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$ROOT_DIR/gv-rv.Core/gv-rv.Core.csproj" />
  </ItemGroup>
</Project>
EOF

cat > "$SRC/Program.cs" <<EOF
using GvRv.Core.Services;

// Contents/MacOS/ -> folder that holds the .app
var bundleParent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
var version = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "version.txt")).Trim();
var log = Path.Combine(bundleParent, "updtest.log");
void Log(string line)
{
    var text = \$"{DateTime.Now:HH:mm:ss.fff} [{version}] {line}";
    Console.WriteLine(text);
    try { File.AppendAllText(log, text + "\n"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
}

Log(\$"start pid={Environment.ProcessId} base={AppContext.BaseDirectory}");
var plan = UpdateInstaller.PlanForCurrentProcess(ReleasePlatformTarget.$TARGET);
Log(\$"plan={plan.Mode} target={plan.TargetPath}");

if (args.Length == 2 && args[0] == "--update")
{
    var closes = UpdateInstaller.Start(plan, args[1], "https://github.com/andysu/gv-rv/releases");
    Log(\$"start-update closes={closes}");
    Thread.Sleep(1500); // the replace script must wait until this process has exited
}

Log("exit");
EOF

echo "Building the test program ($RID)..."
dotnet publish "$SRC/updtest.csproj" -c Release -r "$RID" --self-contained true \
  -p:DebugType=none -p:DebugSymbols=false -o "$WORK_DIR/publish" --nologo -v quiet

make_app() {
  local version="$1" app="$2"
  rm -rf "$app"
  mkdir -p "$app/Contents/MacOS"
  cp -R "$WORK_DIR/publish/." "$app/Contents/MacOS/"
  echo "$version" > "$app/Contents/MacOS/version.txt"
  cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>updtest</string>
  <key>CFBundleIdentifier</key><string>io.github.andysu.GvRvUpdateTest</string>
  <key>CFBundleName</key><string>updtest</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>LSUIElement</key><true/>
</dict>
</plist>
PLIST
  codesign --force --deep --sign - "$app" >/dev/null 2>&1
}

APP="$APPS/updtest.app"
make_app "new" "$WORK_DIR/stage/updtest.app"
rm -f "$WORK_DIR/new.dmg"
hdiutil create -quiet -volname "updtest" -srcfolder "$WORK_DIR/stage" -ov -format UDZO "$WORK_DIR/new.dmg"

PASS=0
FAIL=0
check() {
  local name="$1"; shift
  if "$@"; then echo "  PASS  $name"; PASS=$((PASS + 1)); else echo "  FAIL  $name"; FAIL=$((FAIL + 1)); fi
}

count_lines() { if [[ -f "$LOG" ]]; then grep -c -- "$1" "$LOG" || true; else echo 0; fi; }

wait_for_count() {
  local pattern="$1" count="$2" i
  for i in $(seq 1 60); do
    if [[ "$(count_lines "$pattern")" -ge "$count" ]]; then return 0; fi
    sleep 0.5
  done
  return 1
}

wait_for_line() {
  local pattern="$1" i
  for i in $(seq 1 60); do
    if [[ -f "$LOG" ]] && grep -q -- "$pattern" "$LOG"; then return 0; fi
    sleep 0.5
  done
  return 1
}

version_of() { cat "$APP/Contents/MacOS/version.txt" 2>/dev/null || echo "missing"; }

echo
echo "1. Replace the .app from the .dmg and start the new version"
make_app "old" "$APP"
rm -f "$LOG"
cp "$WORK_DIR/new.dmg" "$DOWNLOADS/updtest.dmg"
"$APP/Contents/MacOS/updtest" --update "$DOWNLOADS/updtest.dmg" >/dev/null
check "plan is ReplaceAppBundle" grep -q "\[old\] plan=ReplaceAppBundle" "$LOG"
check "new version started after the old one exited" wait_for_line "\[new\] start"
check "the .app is the new version" test "$(version_of)" = "new"
check "no updtest.app.new / .old left" test ! -e "$APP.new" -a ! -e "$APP.old"
check "downloaded .dmg removed" test ! -e "$DOWNLOADS/updtest.dmg"
sleep 1
check "the .dmg is no longer mounted" bash -c "! hdiutil info | grep -q '/gv-rv-update\.'"

echo
echo "2. A damaged .dmg keeps the old version"
make_app "old" "$APP"
rm -f "$LOG"
echo "not a disk image" > "$DOWNLOADS/updtest.dmg"
"$APP/Contents/MacOS/updtest" --update "$DOWNLOADS/updtest.dmg" >/dev/null
# The script opens the old .app again: it logs a second "[old] start" and does not update (no --update).
check "old version started again" wait_for_count "\[old\] start" 2
sleep 2
check "the .app is still the old version" test "$(version_of)" = "old"
check "no updtest.app.new / .old left" test ! -e "$APP.new" -a ! -e "$APP.old"

echo
echo "3. Without write access to the folder the update only opens the .dmg"
make_app "old" "$APP"
rm -f "$LOG"
chmod a-w "$APPS"
out="$("$APP/Contents/MacOS/updtest" || true)"
chmod u+w "$APPS"
check "plan is OpenPackage" grep -q "plan=OpenPackage" <<<"$out"
check "the .app is unchanged" test "$(version_of)" = "old"

echo
echo "Log: $LOG"
echo "Replace script log: $DOWNLOADS/update.log"
echo "Result: $PASS passed, $FAIL failed (work directory: $WORK_DIR)"
[[ "$FAIL" -eq 0 ]]
