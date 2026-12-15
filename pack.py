import functools
import http.server
import threading
import hashlib
import json
import os
import pathlib
import plistlib
import shutil
import subprocess
import sys
import xml.etree.ElementTree as xml
import zipfile

Path = pathlib.Path
rid = sys.argv[1]
system, arch = rid.split("-")
version = xml.parse("PepeLoad.csproj").findtext(".//Version")
windows = system == "win"
mac = system == "osx"
suffix = ".exe" if windows else ""
bundle = Path("package/PepeLoad.app" if mac else "package/PepeLoad")
output = bundle / "Contents/MacOS" if mac else bundle
tools = output / "bin"
deps = json.loads(Path("deps.json").read_text(encoding="utf-8"))
tools.mkdir(parents=True)
run = lambda *args: subprocess.run(args, check=True, timeout=600)
run("dotnet","publish","-c","Release","-r",rid,"-o",str(output))
exe = output / ("PepeLoad"+suffix)
def fetch(name):
    url, digest = deps[name]
    file = Path("downloads") / name
    file.parent.mkdir(exist_ok=True)
    run("curl","--fail","--location","--retry","4","--proto","=https","-o",str(file),url)
    if "sha256:"+hashlib.sha256(file.read_bytes()).hexdigest()!=digest:
        raise ValueError(name)
    return file

def unpack(file, name):
    with zipfile.ZipFile(file) as archive:
        entry, = [item for item in archive.namelist() if item.split("/")[-1]==name+suffix]
        with archive.open(entry) as source, (tools/(name+suffix)).open("wb") as target:
            shutil.copyfileobj(source,target)

yt = {"win-x64":"yt-dlp.exe","win-arm64":"yt-dlp_arm64.exe","osx-arm64":"yt-dlp_macos","osx-x64":"yt-dlp_macos","linux-x64":"yt-dlp_linux","linux-arm64":"yt-dlp_linux_aarch64"}
shutil.copyfile(fetch(yt[rid]),tools/("yt-dlp"+suffix))
triple = {"win":"pc-windows-msvc","osx":"apple-darwin","linux":"unknown-linux-gnu"}[system]
cpu = "aarch64" if arch=="arm64" else "x86_64"
unpack(fetch("deno-"+cpu+"-"+triple+".zip"),"deno")
if windows:
    tail = "-winarm64-gpl.zip" if arch=="arm64" else "-win64-gpl.zip"
    ffmpeg = fetch(next(name for name in deps if name.endswith(tail)))
    for tool in ["ffmpeg","ffprobe"]:
        unpack(ffmpeg,tool)
else:
    for tool in ["ffmpeg","ffprobe"]:
        shutil.copyfile(fetch(tool+"-"+("darwin" if mac else "linux")+"-"+arch),tools/tool)

Path("gallery_entry.py").write_text("from gallery_dl import main\nmain()\n")
run(sys.executable,"-m","PyInstaller","--onefile","--name","gallery-dl","--collect-all","gallery_dl","gallery_entry.py")
shutil.copyfile(Path("dist")/("gallery-dl"+suffix),tools/("gallery-dl"+suffix))
for tool in tools.iterdir():
    tool.chmod(0o755)
resources = bundle/"Contents/Resources" if mac else bundle
resources.mkdir(exist_ok=True)
for file in ["Инструкция.txt","Components.txt","deps.json"]:
    shutil.copyfile(file,resources/file)
shutil.copytree("licenses",resources/"licenses")
if system=="linux":
    shutil.copyfile("Icons/05.png",resources/"PepeLoad.png")
if mac:
    shutil.copyfile("Icons/Frog.icns",resources/"Frog.icns")
    info = dict(CFBundleIconFile="Frog.icns",CFBundleIdentifier="com.allinex1337.pepeload",CFBundleExecutable="PepeLoad",CFBundlePackageType="APPL",CFBundleName="PepeLoad",CFBundleVersion=version,CFBundleShortVersionString=version,NSHighResolutionCapable=True)
    (bundle/"Contents/Info.plist").write_bytes(plistlib.dumps(info))
    for file in list(tools.iterdir())+list(output.glob("*.dylib"))+[exe]:
        run("codesign","--force","--sign","-",str(file))
    run("codesign","--force","--sign","-",str(bundle))
    run("codesign","--verify","--deep",str(bundle))
for name in ["yt-dlp","gallery-dl","deno","ffmpeg","ffprobe"]:
    run(str(tools/(name+suffix)),"-version" if name.startswith("ff") else "--version")
run(str(tools/("ffmpeg"+suffix)),"-v","error","-f","lavfi","-i","testsrc2=s=320x240","-frames:v","5","-c:v","libx264","test.mp4")
run(str(tools/("ffprobe"+suffix)),"-v","error","-show_entries","stream=codec_name","test.mp4")
result = subprocess.check_output([str(exe),"--verify"],timeout=60).decode().strip()
assert result==version,result
prefix = ["xvfb-run","-a"] if system=="linux" else []

with zipfile.ZipFile(f"PepeLoad-{version}-{rid}.zip","w",zipfile.ZIP_DEFLATED,compresslevel=5) as archive:
    for file in bundle.rglob("*"):
        if file.is_file():
            archive.write(file,file.relative_to("package").as_posix())
# A core update reuses the bulky, unchanged binaries only after hash checks.
shared = [tools/(name+suffix) for name in ("ffmpeg","ffprobe","deno")]
with zipfile.ZipFile(f"Core-{rid}.zip","w",zipfile.ZIP_DEFLATED,compresslevel=5) as archive:
    for file in bundle.rglob("*"):
        if file.is_file() and file not in shared:
            archive.write(file,file.relative_to("package").as_posix())
    hashes = [hashlib.sha256(file.read_bytes()).hexdigest() for file in shared]
    archive.writestr((tools/"reuse.json").relative_to("package").as_posix(),json.dumps(hashes))
with zipfile.ZipFile(f"Tools-{rid}.zip","w",zipfile.ZIP_DEFLATED,compresslevel=5) as archive:
    for name in ("yt-dlp","gallery-dl"):
        archive.write(tools/(name+suffix),name+suffix)
testdir = Path("Проверка ZIP")
serverdir = Path("fixture")
serverdir.mkdir()
shutil.copyfile("test.mp4",serverdir/"test.mp4")
with zipfile.ZipFile(f"PepeLoad-{version}-{rid}.zip") as archive:
    for entry in archive.infolist():
        path = Path(archive.extract(entry,testdir))
        if not windows:
            path.chmod((entry.external_attr >> 16) & 0o777)
class Fixture(http.server.SimpleHTTPRequestHandler):
    def do_GET(self):
        if self.path!="/resume.pdf":
            return super().do_GET()
        data=bytes(i%251 for i in range(262144))
        resume=self.headers.get("Range")=="bytes=65536-" and self.headers.get("If-Range")=='"stable"'
        self.send_response(206 if resume else 200)
        self.send_header("Content-Type","application/pdf")
        self.send_header("ETag",'"stable"')
        if resume:
            self.send_header("Content-Range","bytes 65536-262143/262144")
        self.send_header("Content-Length",str(len(data)-(65536 if resume else 0)))
        self.end_headers()
        self.wfile.write(data[65536:] if resume else data[:65536])
        self.close_connection=True
handler = functools.partial(Fixture,directory=str(serverdir))

with http.server.ThreadingHTTPServer(("127.0.0.1",0),handler) as server:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    env = dict(os.environ,PEPELOAD_TEST_PORT=str(server.server_port))
    app = (testdir / exe.relative_to("package")).resolve()
    base = testdir / ("PepeLoad Files" if mac else "PepeLoad")
    base.mkdir(exist_ok=True)
    run(str(tools/("ffmpeg"+suffix)),"-v","error","-f","lavfi","-i","testsrc2=s=640x360:r=25","-frames:v","75","-c:v","mpeg4",str(base/"fixture.mp4"))
    subprocess.run(prefix+[str(app),"--smoke"],timeout=120,check=True,env=env)
    server.shutdown()
    base = testdir / ("PepeLoad Files" if mac else "PepeLoad")
    assert (base/"Data/history.json").is_file()
    assert any((base/"Downloads").glob("*.mp4"))
    assert (base/"Downloads/resume.pdf").read_bytes()==bytes(i%251 for i in range(262144))
