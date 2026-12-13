#!/usr/bin/env python3

import re
import os
import sys
import json
import subprocess
import zipfile
import xml.etree.ElementTree as ET

from dotenv import load_dotenv
load_dotenv()

BASE = os.environ.get("BUILD_BASE", "./src")
APP_NAME = os.environ.get("APP_NAME", "MyApp")
project_file = f"{BASE}/{APP_NAME}.csproj"
project_info = ET.parse(project_file)
project_root = project_info.getroot()
product_name = project_root.findtext("./PropertyGroup/RootNamespace")
file_version = project_root.find("./PropertyGroup/FileVersion")
current_version = file_version.text

def logo(new):
    logo = r"""

    ----------------------------------------------------
        ___         __  __    ____        _ __    __
       /   | __  __/ /_/ /_  / __ )__  __(_) /___/ /
      / /| |/ / / / __/ __ \/ __  / / / / / / __  /
     / ___ / /_/ / /_/ / / / /_/ / /_/ / / / /_/ /
    /_/  |_\__,_/\__/_/ /_/_____/\__,_/_/_/\__,_/

    A script that reads and increments version numbers

    """
    print(logo)
    print(f"    incrementing to {new} \n")

def display_help():

    help_text = r""" 

    ----------------------------------------------------
        ___         __  __    ____        _ __    __
       /   | __  __/ /_/ /_  / __ )__  __(_) /___/ /
      / /| |/ / / / __/ __ \/ __  / / / / / / __  /
     / ___ / /_/ / /_/ / / / /_/ / /_/ / / / /_/ /
    /_/  |_\__,_/\__/_/ /_/_____/\__,_/_/_/\__,_/
  
    A script that reads and increments version numbers

    ./build help    this message
    ./build         display current build number
    ./build build   increment x.x.+ and run docker compose build
    ./build minor   increment x.+.0 and run docker compose build
    ./build major   increment +.0.0 and run docker compose build

    export BUILD_BASE=foldername to run within foldername/
    ----------------------------------------------------

    """
    print(help_text)

def prepare(source=None,version=None):
    subprocess.run(["cp", "-R", source, f"build/build/v{version}"],check=True)
    return "Project Build Ready"

def build(version=None,filename=f"{product_name}.csproj"):
    subprocess.run(
    ["dotnet", "publish", filename, "-c", "Release", "-o", f"../../output/v{version}"],
    cwd=f"build/build/v{version}",
    check=True)
    return "Project Build Complete"

def package(version=None):
    subprocess.run(["mkdir","-p", f"{product_name}_{version}"],cwd=f"build/package", check=True)
    subprocess.run(["cp", f"build/output/v{version}/{product_name}.dll", f"build/package/{product_name}_{version}/{product_name}.dll"],check=True)
    return f"{product_name}_{version} created"

def branch(version, description):    
    subprocess.run(["git", "checkout", "-b", f"{version}"],check=True)
    subprocess.run(["git", "add", "."],check=True)
    subprocess.run(["git", "commit", "-m", f"{description}"],check=True)
    subprocess.run(["git", "push", "--set-upstream", "origin", f"{version}"],check=True)

def update_meta(version=None,filename=None):
    with open(filename, "r", encoding="utf-8") as file:
        data = json.load(file)

    data['version'] = version

    with open(f"build/package/{product_name}_{version}/meta.json", "w", encoding="utf-8") as file:
        json.dump(data, file, indent=4, ensure_ascii=False)

    return f"{filename} updated to {version}"

def create_zip(version=None):
    product = str(version).split('.')[0]
    major = str(version).split('.')[1]
    subprocess.run(["mkdir", "-p", f"build/releases/download/{product}.{major}/v{version}/"],check=True)
    with zipfile.ZipFile(f"build/releases/download/{product}.{major}/v{version}/{APP_NAME}_{version}.zip", "w", zipfile.ZIP_DEFLATED) as zipf:
        for root, dirs, files in os.walk(f"build/package/{APP_NAME}_{version}/"):
            for filename in files:
                filepath = os.path.join(root, filename)
                # Store filename only, without folder paths
                zipf.write(filepath, arcname=filename)

    return f"created build/releases/download/{product}.{major}/v{version}/{APP_NAME}_{version}.zip"

def update_version(argument=None):
    match = re.search(r"(\d+)\.(\d+)\.(\d+)\.(\d+)\s*$", current_version, re.MULTILINE)
    product, major, minor, patch = map(int, match.groups())

    match argument:
        case None:
            print(current_version)
            display_help()
            sys.exit(0)
        case "help":
            display_help()
            sys.exit(0)
        case "build":
            patch += 1
        case "minor":
            minor += 1
            patch = 0
        case "major":
            major += 1
            minor = 0
            patch = 0
        case _:
            if re.fullmatch(r"\d+\.\d+\.\d+\.\d+", argument):
                product, major, minor, patch = map(int, argument.split("."))
    new_version = f"{product}.{major}.{minor}.{patch}"
    return new_version

def update_project_version(version=None,filename=None):
    if file_version is not None:
        file_version.text = new_version
    project_info.write(project_file,encoding="utf-8",xml_declaration=True)
    return f"updated {filename} to {version}"

if __name__ == "__main__":
    match len(sys.argv):
        case 0:
            argument = None
        case 2:
            argument = sys.argv[1]
            description = "none"
        case 3:
            argument = sys.argv[1]
            description = sys.argv[2]
        case _:
            display_help()
            sys.exit(1)

    print(argument)
    print(description)

    #argument = sys.argv[1] if len(sys.argv) > 1 else None
    #description = sys.argv[2] if len(sys.argv) = 2 else "no description"

    print(f"Product: {product_name}")
    print(f"Version: {current_version}")

    new_version = update_version(argument)
    print(f"New Version: {new_version}")

    new_build = prepare(source="./src",version=new_version)
    print(new_build)

    increment_project_version = update_project_version(version=new_version,filename=project_file)
    print(increment_project_version)

    build_project_files = build(version=new_version)
    print(build_project_files)

    package_project_files = package(version=new_version)
    print(package_project_files)

    package_project_meta = update_meta(filename=f"{BASE}/meta.json",version=new_version)
    print(package_project_meta)

    print(create_zip(version=new_version))

    branch = branch(new_version,description)
    print(branch)
    
    print(f"updated {product_name} - see build/package for releases")

