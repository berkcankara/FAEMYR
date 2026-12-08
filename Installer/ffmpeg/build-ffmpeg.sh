#!/usr/bin/env bash
# Builds the audio-only FFmpeg/FFprobe pair that Faemyr ships in tools/.
#
# Licence: the result is LGPL-2.1-or-later. No --enable-gpl, no
# --enable-version3, no --enable-nonfree and no external codec libraries;
# zlib (zlib licence) is the only third-party library linked in.
#
# Run in an MSYS2 UCRT64 shell (Installer/build-ffmpeg.ps1 does this):
#   build-ffmpeg.sh <ffmpeg-source-dir> <build-dir> <output-dir>
# Requires: make diffutils pkgconf mingw-w64-ucrt-x86_64-{gcc,nasm,zlib}
set -euo pipefail
src=$(cd "$1" && pwd)
build=$2
out=$3
mkdir -p "$build" "$out"
build=$(cd "$build" && pwd)
out=$(cd "$out" && pwd)

# Every native audio decoder: the declarations between "audio codecs" and
# "subtitles" in allcodecs.c (audio, PCM, DPCM and ADPCM groups).
audio_decoders=$(awk '/\/\* audio codecs \*\//{a=1} /\/\* subtitles \*\//{a=0} a' "$src/libavcodec/allcodecs.c" \
  | grep -o 'ff_[a-z0-9_]*_decoder' | sed 's/^ff_//; s/_decoder$//' | sort -u | paste -sd, -)
# Embedded cover art is described by ffprobe; these decoders read its size.
image_decoders=mjpeg,png,bmp,gif,tiff,webp
# Encoders Faemyr uses: PCM for playback/analysis pipes, FLAC and ALAC for its
# self-tests.
pcm_encoders=$(grep -o 'ff_pcm_[a-z0-9_]*_encoder' "$src/libavcodec/allcodecs.c" | sed 's/^ff_//; s/_encoder$//' | sort -u | paste -sd, -)
pcm_muxers=$(grep -o 'ff_pcm_[a-z0-9_]*_muxer' "$src/libavformat/allformats.c" | sed 's/^ff_//; s/_muxer$//' | sort -u | paste -sd, -)

cd "$build"
"$src/configure" \
  --prefix=/opt/ffmpeg-faemyr \
  --extra-version=faemyr \
  --disable-gpl --disable-nonfree \
  --disable-autodetect --enable-zlib \
  --disable-network \
  --disable-debug --disable-doc --disable-ffplay \
  --disable-decoders --enable-decoder="$audio_decoders,$image_decoders" \
  --disable-encoders --enable-encoder="$pcm_encoders,flac,alac" \
  --disable-muxers --enable-muxer="$pcm_muxers,wav,w64,aiff,flac,ipod,mov,mp4,null" \
  --disable-protocols --enable-protocol=file,pipe \
  --disable-indevs --enable-indev=lavfi --disable-outdevs \
  --pkg-config-flags=--static --extra-ldflags=-static \
  | tee "$out/configure-output.txt"

# Map the local build directories to neutral names so the compiled __FILE__
# strings carry no local paths (and so no user name). Passed to make, not
# configure, so the flags stay out of the recorded configuration as well.
map="-ffile-prefix-map=$(cygpath -m "$src")=ffmpeg -ffile-prefix-map=$src=ffmpeg -ffile-prefix-map=$(cygpath -m "$build")=build -ffile-prefix-map=$build=build"
make -j"$(nproc)" CC="gcc $map"
cp ffmpeg.exe ffprobe.exe "$out/"
strip "$out/ffmpeg.exe" "$out/ffprobe.exe"
# Record the exact configuration next to the binaries.
"$out/ffmpeg.exe" -hide_banner -version > "$out/FFmpeg-build.txt"
"$out/ffmpeg.exe" -hide_banner -L >> "$out/FFmpeg-build.txt"
