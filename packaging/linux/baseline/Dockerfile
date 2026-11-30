# The image packaging/linux/build-linux.sh compiles circuitRF's own native Linux programs in (the
# geometry kernel and the gdstk worker), so they start on every distribution at or above the floor
# baseline.env names. Every ARG comes from baseline.env; build-linux.sh passes them, and tags the
# image by the hash of this file and that one, so editing either builds a fresh image.
#
# It holds a toolchain and nothing of circuitRF's: the repository and the per-user build caches are
# mounted at run time, at the same paths as on the host.
ARG BASELINE_IMAGE=ubuntu:22.04
FROM ${BASELINE_IMAGE}

ARG CMAKE_VERSION
ARG CMAKE_SHA256_X64
ARG CMAKE_SHA256_ARM64
ENV DEBIAN_FRONTEND=noninteractive

# The native compiler, and the cross compiler for the OTHER architecture, so one image builds both
# Linux RIDs exactly as tools/geometry-worker/build.sh does on a host (crossbuild-essential-*).
RUN set -eu; \
    case "$(dpkg --print-architecture)" in \
      amd64) cross=crossbuild-essential-arm64; cmake_arch=x86_64;  cmake_sha="$CMAKE_SHA256_X64" ;; \
      arm64) cross=crossbuild-essential-amd64; cmake_arch=aarch64; cmake_sha="$CMAKE_SHA256_ARM64" ;; \
      *) echo "no baseline image for $(dpkg --print-architecture)"; exit 1 ;; \
    esac; \
    apt-get update; \
    apt-get install -y --no-install-recommends build-essential binutils ca-certificates curl tar make "$cross"; \
    rm -rf /var/lib/apt/lists/*; \
    curl -fsSL -o /tmp/cmake.tar.gz \
      "https://github.com/Kitware/CMake/releases/download/v${CMAKE_VERSION}/cmake-${CMAKE_VERSION}-linux-${cmake_arch}.tar.gz"; \
    echo "${cmake_sha}  /tmp/cmake.tar.gz" | sha256sum -c -; \
    tar -xzf /tmp/cmake.tar.gz -C /opt; \
    rm /tmp/cmake.tar.gz; \
    ln -s "/opt/cmake-${CMAKE_VERSION}-linux-${cmake_arch}/bin/cmake" /usr/local/bin/cmake; \
    cmake --version
