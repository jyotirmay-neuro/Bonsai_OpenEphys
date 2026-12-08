# Use the released upstream source with the pinned CMake build description.
find_package(Git REQUIRED)
execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${SOURCE}/libsodium"
  fetch --depth 1 origin bc5892beb87c388e123baa7c8f4862f30d9206a7
  COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${SOURCE}/libsodium"
  checkout --detach bc5892beb87c388e123baa7c8f4862f30d9206a7
  COMMAND_ERROR_IS_FATAL ANY)
file(READ "${SOURCE}/CMakeLists.txt" configuration)
string(REPLACE "set(VERSION 1.0.20)" "set(VERSION 1.0.22)" configuration "${configuration}")
string(REPLACE "set(SODIUM_LIBRARY_VERSION_MINOR 2)" "set(SODIUM_LIBRARY_VERSION_MINOR 4)"
  configuration "${configuration}")
# The pinned wrapper predates the ARM64 Argon2 implementation added upstream.
# Include its guarded source on every platform, including universal macOS builds.
if(NOT configuration MATCHES "argon2-fill-block-neon[.]c")
  set(reference "    libsodium/src/libsodium/crypto_pwhash/argon2/argon2-fill-block-ref.c")
  string(FIND "${configuration}" "${reference}" reference_offset)
  if(reference_offset EQUAL -1)
    message(FATAL_ERROR "libsodium wrapper no longer contains the expected Argon2 source list")
  endif()
  string(REPLACE "${reference}"
    "    libsodium/src/libsodium/crypto_pwhash/argon2/argon2-fill-block-neon.c\n${reference}"
    configuration "${configuration}")
endif()
file(WRITE "${SOURCE}/CMakeLists.txt" "${configuration}")
