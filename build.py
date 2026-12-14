#!/usr/bin/env python3
"""Portable developer build; no security-policy changes or workstation paths."""
import argparse, pathlib, subprocess, shutil, sys
root=pathlib.Path(__file__).resolve().parent
p=argparse.ArgumentParser()
p.add_argument('--dotnet',default='dotnet')
p.add_argument('--compatibility-compiler',type=pathlib.Path)
p.add_argument('--tests',action='store_true',help='Also run the offline-fixture regression')
p.add_argument('--test-only',action='store_true')
a=p.parse_args()
extra=[]
if a.compatibility_compiler:
    compiler=a.compatibility_compiler.resolve()
    if not (compiler/'csc.exe').is_file():p.error('csc.exe not found in compatibility compiler directory')
    extra=['-p:UseCompatibilityCompiler=true','-p:CompatibilityCompilerPath='+str(compiler)]
def run(args):
    subprocess.run([a.dotnet,*args],cwd=root,check=True)
if not a.test_only:
    run(['publish','src/BambuBar/BambuBar.csproj','-t:Rebuild','-c','Release','-r','win-x64','-o','artifacts/publish','--nologo','-nodeReuse:false',*extra])
    out=root/'artifacts/publish'
    shutil.copy2(root/'LICENSE',out/'LICENSE.txt')
    shutil.copytree(root/'Licenses',out/'Licenses',dirs_exist_ok=True)
    shutil.copy2(root/'packaging/安装说明.txt',out/'安装说明.txt')
    shutil.copy2(root/'src/BambuBar/Resources/CrealityMonitor.png',out/'Creality-Monitor-icon.png')
if a.tests or a.test_only:
    run(['run','--project','tests/CrealityBar.Verification/CrealityBar.Verification.csproj','-c','Release',*extra,'--','tests/CrealityBar.Verification/Fixtures'])
print('Completed. Publish output: artifacts/publish (unless --test-only).')
