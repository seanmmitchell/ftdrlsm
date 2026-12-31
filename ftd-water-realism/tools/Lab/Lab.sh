#!/bin/sh
# Build and run the lab. Usage: Lab.sh <output folder> [options], see Program.cs
cd "$(dirname "$0")/../.." || exit 1
D=$(head -1 .dotnet-path | tr -d '\r'); out=$1; shift
[ tools/ShaderCompiler/bin/Release/net10.0/ShaderCompiler.dll -nt tools/ShaderCompiler/Program.cs ] || "$D" build tools/ShaderCompiler/ShaderCompiler.csproj -c Release -v q -nologo
C=tools/ShaderCompiler/bin/Release/net10.0/ShaderCompiler.dll
"$D" $C src/Shaders build/shaders | grep -vE 'X3556|X4000|X3571|X3579'
"$D" $C tools/Lab/Shaders build/lab | grep -vE 'X3556|X4000|X3571|up to date, 0 failed' || true
"$D" build tools/Lab/Lab.csproj -c Release -v q -nologo > build/lab.log 2>&1 || { grep error build/lab.log | sort -u | sed 's/\[C:.*//'; exit 1; }
"$D" tools/Lab/bin/Release/net10.0/Lab.dll build/shaders build/lab "$out" "$@"
