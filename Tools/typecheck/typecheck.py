"""License-free C# type-check (pass --vam-plugin to check VaMPlugin/**/*.cs at C# 6 instead) of Assets/**/*.cs against a Unity editor's managed assemblies.

Usage: python Tools/typecheck/typecheck.py <UnityEditorDataManagedUnityEngineDir>
  e.g. /opt/unity/Editor/Data/Managed/UnityEngine  (GameCI image)  or
       "C:/Program Files/Unity/Hub/Editor/6000.0.66f2/Editor/Data/Managed/UnityEngine"
Package APIs come from PackageStubs.cs (signatures copied from the pinned package sources).
This does NOT replace the real Unity compile/build; it catches C# and UnityEngine API errors early.
Requires the .NET 8 SDK.
"""
import pathlib, subprocess, sys, tempfile
root = pathlib.Path(__file__).resolve().parents[2]
args = [a for a in sys.argv[1:] if not a.startswith('--')]
plugin = '--vam-plugin' in sys.argv
managed = pathlib.Path(args[0]).resolve()
dlls = sorted(p for p in managed.glob('*.dll') if not p.name.startswith('Unity.Cecil'))
if not dlls: sys.exit(f'No Unity assemblies in {managed}')
here = pathlib.Path(__file__).parent
sources = (f'<Compile Include="{root}/VaMPlugin/**/*.cs" /><Compile Include="{here}/vam/VaMStubs.cs" />' if plugin else
           f'<Compile Include="{root}/Assets/**/*.cs" /><Compile Include="{here}/PackageStubs.cs" />')
refs = '\n'.join(f'    <Reference Include="{p.stem}"><HintPath>{p}</HintPath><Private>false</Private></Reference>' for p in dlls)
proj = f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>netstandard2.1</TargetFramework><LangVersion>{'6' if plugin else '9.0'}</LangVersion><EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  <DefineConstants>UNITY_EDITOR;UNITY_ANDROID;UNITY_6000_0_OR_NEWER;UNITY_INCLUDE_TESTS</DefineConstants><NoWarn>CS1998</NoWarn></PropertyGroup>
  <ItemGroup>{sources}
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" /><PackageReference Include="NUnit" Version="3.14.0" /></ItemGroup>
  <ItemGroup>
{refs}
  </ItemGroup>
</Project>'''
with tempfile.TemporaryDirectory() as d:
    p = pathlib.Path(d) / 'typecheck.csproj'; p.write_text(proj)
    r = subprocess.run(['dotnet', 'build', str(p), '-nologo', '-clp:NoSummary'], text=True)
    sys.exit(r.returncode)
