file(SHA256 "${EXE}" digest)
file(WRITE "${EXE}.version" "${TOOL} ${VERSION} ${digest}\n")
