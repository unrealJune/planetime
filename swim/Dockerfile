# syntax=docker/dockerfile:1

# The SWIM service:  docker build -t planetime-swim swim
#
# Built on the machine's own platform and, where that is another one, across: compiling in an emulator takes minutes.
FROM --platform=$BUILDPLATFORM rust:1.101-slim-trixie AS build
ARG TARGETARCH
WORKDIR /src
RUN case "$TARGETARCH" in amd64) echo x86_64 x86-64 ;; arm64) echo aarch64 aarch64 ;; *) exit 1 ;; esac > /arch \
    && read -r rust gcc < /arch \
    && rustup target add "$rust-unknown-linux-gnu" \
    && if [ "$(uname -m)" != "$rust" ]; then \
         apt-get update && apt-get install -y --no-install-recommends "gcc-$gcc-linux-gnu" "libc6-dev-$TARGETARCH-cross" \
         && printf '[target.%s-unknown-linux-gnu]\nlinker = "%s-linux-gnu-gcc"\n' "$rust" "$rust" >> "$CARGO_HOME/config.toml"; \
       fi
COPY . .
RUN read -r rust gcc < /arch \
    && cargo build --release --locked --target "$rust-unknown-linux-gnu" \
    && cp "target/$rust-unknown-linux-gnu/release/planetime-swim" /planetime-swim \
    && mkdir /data

# glibc, libssl and certificates, which Solace's library needs, and nothing else: not even a shell. That library is not
# in here, because it is not ours to hand out. README.md says where it comes from.
FROM gcr.io/distroless/cc-debian13:nonroot
COPY --from=build /planetime-swim /planetime-swim
# For SWIM_DATA: a new volume takes its owner from here.
COPY --from=build --chown=65532:65532 /data /data
ENV SWIM_LISTEN=0.0.0.0:8090
EXPOSE 8090
ENTRYPOINT ["/planetime-swim"]
