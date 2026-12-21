# Compila o libsrt (com criptografia pelo mbedtls) para o Android, com o NDK. Sai em app/lib/<abi>/libsrt.so, que o app empacota.
# As fontes são baixadas do GitHub nas versões fixadas abaixo, para nativo/fontes (fora do git), e compiladas em nativo/obj.
# Uso: powershell -File nativo/compilar-srt.ps1   (precisa do NDK, do CMake e do Ninja)
#      powershell -File nativo/compilar-srt.ps1 -Abis x86_64   (so o do emulador x86_64 do sandbox de DEV; -Emulador soma o x86_64 aos de sempre)
param(
    [string]$Ndk = "",
    [string[]]$Abis = @("arm64-v8a", "armeabi-v7a"),
    # Soma o x86_64 ao que sai: so o emulador x86_64 do build DEV usa (app/lib/x86_64). O app de quem usa nunca o leva (ver Streemu.Proto.csproj).
    [switch]$Emulador,
    # Onde estao (ou serao baixadas) as fontes do SRT e do mbedtls; por padrao nativo/fontes. Serve para reusar as de outro checkout, sem baixar de novo.
    [string]$Fontes = "",
    [int]$Api = 26
)
$ErrorActionPreference = "Stop"
$SrtTag = "v1.5.7"
$MbedTag = "v3.6.8"   # LTS

$raiz = Split-Path -Parent $PSScriptRoot
$FontesDeFora = [bool]$Fontes   # antes da linha de baixo: o PowerShell não diferencia $Fontes de $fontes
$fontes = if ($Fontes) { $Fontes } else { Join-Path $PSScriptRoot "fontes" }
if ($Emulador -and ($Abis -notcontains "x86_64")) { $Abis = @($Abis) + "x86_64" }
$obj = Join-Path $PSScriptRoot "obj"
if (-not $Ndk) {
    $pasta = Join-Path $env:LOCALAPPDATA "Android\Sdk\ndk"
    $Ndk = (Get-ChildItem $pasta -Directory | Sort-Object { [version]$_.Name } | Select-Object -Last 1).FullName
}
$toolchain = Join-Path $Ndk "build\cmake\android.toolchain.cmake"
if (-not (Test-Path $toolchain)) { throw "NDK não encontrado ($Ndk)" }
Write-Host "NDK: $Ndk"

function Clonar($url, $tag, $destino) {
    if (Test-Path $destino) {
        # o mbedtls tem duas tags no mesmo commit (v3.6.8 e mbedtls-3.6.8): "describe" devolveria so uma e apagaria a fonte certa
        $atuais = @(git -C $destino tag --points-at HEAD 2>$null)
        if ($atuais -contains $tag) { return }
        # pasta passada por -Fontes não é deste script: pode ter trabalho de alguém, então nunca é apagada
        if ($FontesDeFora) { throw "$destino não está na tag $tag. Ponha a fonte certa nela ou rode sem -Fontes." }
        Remove-Item -Recurse -Force $destino
    }
    # o mbedtls 3.6 precisa do submódulo "framework" até para configurar
    git -c advice.detachedHead=false clone --quiet --depth 1 --recurse-submodules --shallow-submodules --branch $tag $url $destino
    if ($LASTEXITCODE -ne 0) { throw "git clone $url falhou" }
}
New-Item -ItemType Directory -Force $fontes | Out-Null
Clonar "https://github.com/Mbed-TLS/mbedtls.git" $MbedTag (Join-Path $fontes "mbedtls")
Clonar "https://github.com/Haivision/srt.git" $SrtTag (Join-Path $fontes "srt")

function Invoke-CMakeStep([string[]]$a) { & cmake @a; if ($LASTEXITCODE -ne 0) { throw "cmake falhou: $a" } }

# O cache do CMake guarda a pasta da fonte: trocar de -Fontes com o obj antigo daria "source does not match". Só apaga dentro de nativo/obj.
function Limpar-CacheDeOutraFonte($build, $fonte) {
    $cache = Join-Path $build "CMakeCache.txt"
    if (-not (Test-Path $cache)) { return }
    $linha = Select-String -LiteralPath $cache -Pattern '^CMAKE_HOME_DIRECTORY:INTERNAL=(.*)$' | Select-Object -First 1
    $antes = if ($linha) { $linha.Matches[0].Groups[1].Value } else { "" }
    if ($antes -ne (Resolve-Path $fonte).Path.Replace('\', '/')) { Remove-Item -Recurse -Force $build }
}

foreach ($abi in $Abis) {
    $comum = @("-G", "Ninja", "-DCMAKE_BUILD_TYPE=Release", "-DCMAKE_TOOLCHAIN_FILE=$toolchain",
               "-DANDROID_ABI=$abi", "-DANDROID_PLATFORM=android-$Api", "-DANDROID_STL=c++_static",
               "-DCMAKE_POSITION_INDEPENDENT_CODE=ON")
    $prefixo = Join-Path $obj "$abi\prefixo"

    # mbedtls estático, só a biblioteca (sem testes nem programas)
    $bm = Join-Path $obj "$abi\mbedtls"
    Limpar-CacheDeOutraFonte $bm (Join-Path $fontes "mbedtls")
    Invoke-CMakeStep ($comum + @("-S", (Join-Path $fontes "mbedtls"), "-B", $bm, "-DCMAKE_INSTALL_PREFIX=$prefixo",
                      "-DENABLE_TESTING=OFF", "-DENABLE_PROGRAMS=OFF", "-DUSE_SHARED_MBEDTLS_LIBRARY=OFF", "-DUSE_STATIC_MBEDTLS_LIBRARY=ON"))
    Invoke-CMakeStep @("--build", $bm, "--target", "install")

    # srt compartilhado (libsrt.so), com o mbedtls e o libc++ dentro: o app só carrega este arquivo
    $bs = Join-Path $obj "$abi\srt"
    Limpar-CacheDeOutraFonte $bs (Join-Path $fontes "srt")
    Invoke-CMakeStep ($comum + @("-S", (Join-Path $fontes "srt"), "-B", $bs, "-DCMAKE_INSTALL_PREFIX=$prefixo", "-DCMAKE_PREFIX_PATH=$prefixo",
                      "-DENABLE_ENCRYPTION=ON", "-DUSE_ENCLIB=mbedtls",
                      # caminhos diretos: o toolchain do Android restringe o find_package ao sysroot e o FindMbedTLS do SRT não acharia o prefixo.
                      # Com SSL_LIBRARY_DIRS preenchido, o CMakeLists do SRT pula a busca e usa estes.
                      "-DSSL_INCLUDE_DIRS=$prefixo/include", "-DSSL_LIBRARY_DIRS=$prefixo/lib",
                      "-DSSL_LIBRARIES=$prefixo/lib/libmbedtls.a;$prefixo/lib/libmbedx509.a;$prefixo/lib/libmbedcrypto.a;$prefixo/lib/libeverest.a;$prefixo/lib/libp256m.a",
                      "-DENABLE_SHARED=ON", "-DENABLE_STATIC=OFF", "-DENABLE_APPS=OFF", "-DENABLE_LOGGING=ON", "-DENABLE_BONDING=OFF"))
    Invoke-CMakeStep @("--build", $bs)

    $saida = Join-Path $raiz "app\lib\$abi"
    New-Item -ItemType Directory -Force $saida | Out-Null
    $so = Get-ChildItem $bs -Filter "libsrt.so*" | Where-Object { -not $_.PSIsContainer -and $_.Name -match '^libsrt\.so(\.\d+)*$' } | Sort-Object Length -Descending | Select-Object -First 1
    if (-not $so) { throw "O build do SRT não gerou libsrt.so para $abi." }
    $strip = Join-Path $Ndk "toolchains\llvm\prebuilt\windows-x86_64\bin\llvm-strip.exe"
    & $strip --strip-unneeded -o (Join-Path $saida "libsrt.so") $so.FullName
    if ($LASTEXITCODE -ne 0) { throw "llvm-strip falhou para $abi." }
    Write-Host "OK: $saida\libsrt.so ($([math]::Round((Get-Item (Join-Path $saida 'libsrt.so')).Length / 1KB)) KB, SRT $SrtTag + mbedtls $MbedTag)"
}
