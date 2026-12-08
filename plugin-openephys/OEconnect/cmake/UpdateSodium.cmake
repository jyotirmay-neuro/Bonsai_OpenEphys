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
file(WRITE "${SOURCE}/CMakeLists.txt" "${configuration}")
