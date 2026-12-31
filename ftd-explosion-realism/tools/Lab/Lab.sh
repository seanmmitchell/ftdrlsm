#!/bin/sh
# Build and run the lab. Usage: Lab.sh <output folder> [options], see Program.cs.
# scene=a,b,c or scene=all runs several scenes at the same time. Safe to call several times at once in one folder.
cd "$(dirname "$0")/../.." || exit 1
D=$(head -1 .dotnet-path | tr -d '\r'); out=$1; shift; mkdir -p build
n=0; until mkdir build/lab.lock 2>/dev/null; do n=$((n+1)); [ $n -gt 200 ] && { echo "build/lab.lock is in the way, delete it"; exit 1; }; sleep 0.3; done; trap 'rmdir build/lab.lock 2>/dev/null' EXIT INT TERM
[ tools/ShaderCompiler/bin/Release/net10.0/ShaderCompiler.dll -nt tools/ShaderCompiler/Program.cs ] || "$D" build tools/ShaderCompiler/ShaderCompiler.csproj -c Release -v q -nologo > /dev/null
C=tools/ShaderCompiler/bin/Release/net10.0/ShaderCompiler.dll
"$D" $C src/Shaders build/shaders > build/shaders.log 2>&1; ok=$?; grep -vE 'X3556|X4000|X3571|X3579|up to date, 0 failed' build/shaders.log; [ $ok = 0 ] || exit 1
"$D" $C tools/Lab/Shaders build/lab | grep -vE 'X3556|up to date, 0 failed'
# A mirror can bring back an older file, which a build by time stamps would not notice.
"$D" build tools/Lab/Lab.csproj --no-incremental -c Release -v q -nologo > build/lab.log 2>&1 || { grep error build/lab.log | sort -u | sed 's/\[C:.*//'; exit 1; }
rmdir build/lab.lock; trap - EXIT INT TERM
scenes=big; for a in "$@"; do case $a in scene=*) scenes=${a#scene=};; esac; done
[ "$scenes" = all ] && scenes=air,big,breach,sea,deep,volley,deck,magazine,sealed,land,night,inside
fail=0; jobs=; for s in $(echo "$scenes" | tr ',' ' '); do "$D" tools/Lab/bin/Release/net10.0/Lab.dll build/shaders build/lab "$out" "$@" "scene=$s" & jobs="$jobs $!"; done
for j in $jobs; do wait "$j" || fail=1; done; exit $fail
