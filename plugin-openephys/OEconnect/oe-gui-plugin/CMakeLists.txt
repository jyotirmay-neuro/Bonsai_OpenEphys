# OEconnect — Open Ephys GUI plugin build (stage 2).
#
# This plugin-GUI version (1.0.x) builds plugins *inside the GUI CMake tree*:
# each plugin links open-ephys.lib and uses the in-tree `open-ephys` target
# (external/plugin-GUI/Plugins/PluginRules.cmake). Rather than rebuild the GUI
# inside our configure, we use the standard two-stage flow:
#
#   Stage 1  build the GUI once:
#     cmake -S external/plugin-GUI -B external/plugin-GUI/Build -A x64
#     cmake --build external/plugin-GUI/Build --config Release --target open-ephys
#
#   Stage 2  build this plugin against the GUI's headers + open-ephys.lib:
#     cmake -S plugin-openephys/OEconnect/oe-gui-plugin -B <build> -A x64 \
#           -DOPEN_EPHYS_LIB=<...>/external/plugin-GUI/Build/Release/open-ephys.lib
#     cmake --build <build> --config Release
#
# See build-oe-plugin.ps1 (sibling) which automates both stages.

cmake_minimum_required(VERSION 3.20)
project(OEconnectOEPlugin LANGUAGES C CXX VERSION 0.1.0)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

get_filename_component(OEC_ROOT  ${CMAKE_CURRENT_SOURCE_DIR}/.. ABSOLUTE)
get_filename_component(REPO_ROOT ${OEC_ROOT}/../.. ABSOLUTE)
set(GUI_BASE_DIR ${OEC_ROOT}/external/plugin-GUI CACHE PATH "Open Ephys plugin-GUI source root")
set(JUCE_DIRECTORY ${GUI_BASE_DIR}/JuceLibraryCode)

# Path to open-ephys.lib produced by the stage-1 GUI build (required on MSVC,
# where the plugin imports JUCE symbols exported by the open-ephys executable).
set(OPEN_EPHYS_LIB "" CACHE FILEPATH "Path to open-ephys.lib from a built GUI (MSVC)")

if(NOT EXISTS ${GUI_BASE_DIR}/CMakeLists.txt)
  message(FATAL_ERROR
    "plugin-GUI submodule not initialized at ${GUI_BASE_DIR}. "
    "Run: git submodule update --init --recursive")
endif()
if(NOT EXISTS ${JUCE_DIRECTORY}/JuceHeader.h)
  message(FATAL_ERROR
    "JuceHeader.h not found. Configure the GUI first (stage 1) so it is generated.")
endif()

# --- native protocol lib (static, embedded into the plugin DLL) ---
set(OEC_BUILD_TESTS  OFF CACHE BOOL "" FORCE)
set(OEC_BUILD_SHARED OFF CACHE BOOL "" FORCE)
add_subdirectory(${REPO_ROOT}/libshared/oeconnect ${CMAKE_BINARY_DIR}/liboeconnect)

# --- libzmq + cppzmq (static) ---
set(CMAKE_POLICY_VERSION_MINIMUM 3.5 CACHE STRING "" FORCE)
include(FetchContent)
set(ENABLE_CURVE ON CACHE BOOL "" FORCE)
set(SODIUM_DISABLE_TESTS ON CACHE BOOL "" FORCE)
set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
FetchContent_Declare(sodium
  GIT_REPOSITORY https://github.com/robinlinden/libsodium-cmake.git
  GIT_TAG 9b2848dfc1b917a9410f0de9d81059b26cbfaa8d
  PATCH_COMMAND "${CMAKE_COMMAND}" "-DSOURCE=<SOURCE_DIR>"
                -P "${CMAKE_CURRENT_LIST_DIR}/../cmake/UpdateSodium.cmake")
FetchContent_MakeAvailable(sodium)
set(SODIUM_INCLUDE_DIRS "${sodium_SOURCE_DIR}/libsodium/src/libsodium/include")
if(MSVC)
  set(SODIUM_LIBRARIES "${sodium_BINARY_DIR}/$<CONFIG>/sodium.lib")
else()
  set(SODIUM_LIBRARIES "${sodium_BINARY_DIR}/libsodium.a")
endif()
set(WITH_LIBSODIUM ON CACHE BOOL "" FORCE)
set(WITH_LIBSODIUM_STATIC ON CACHE BOOL "" FORCE)
set(ZMQ_BUILD_TESTS    OFF CACHE BOOL "" FORCE)
set(WITH_PERF_TOOL     OFF CACHE BOOL "" FORCE)
set(BUILD_SHARED       OFF CACHE BOOL "" FORCE)
set(BUILD_STATIC       ON  CACHE BOOL "" FORCE)
set(WITH_DOC           OFF CACHE BOOL "" FORCE)
set(CPPZMQ_BUILD_TESTS OFF CACHE BOOL "" FORCE)
FetchContent_Declare(libzmq GIT_REPOSITORY https://github.com/zeromq/libzmq.git GIT_TAG v4.3.5)
FetchContent_Declare(cppzmq GIT_REPOSITORY https://github.com/zeromq/cppzmq.git GIT_TAG v4.11.0)
FetchContent_MakeAvailable(libzmq cppzmq)
add_dependencies(libzmq-static sodium)

# --- OEconnect plugin ---
if(APPLE)
  set(OEC_PLUGIN_LIBRARY_TYPE MODULE)
else()
  set(OEC_PLUGIN_LIBRARY_TYPE SHARED)
endif()
add_library(OEconnect ${OEC_PLUGIN_LIBRARY_TYPE}
  ${OEC_ROOT}/OpenEphysLib.cpp
  ${OEC_ROOT}/Source/OEconnectProcessor.cpp
  ${OEC_ROOT}/Source/OEconnectJuceProcessor.cpp
  ${OEC_ROOT}/Source/OEconnectEditor.cpp
  ${OEC_ROOT}/Source/Transport/ShmemTransport.cpp
  ${OEC_ROOT}/Source/Transport/ZmqTransport.cpp
  ${OEC_ROOT}/Source/Boards/FileReaderAdapter.cpp
  ${OEC_ROOT}/Source/Sync/DriftEmitter.cpp
  ${OEC_ROOT}/Source/Util/SlowCmdWorker.cpp
)
set_target_properties(OEconnect PROPERTIES PREFIX "" OUTPUT_NAME "OEconnect")

target_include_directories(OEconnect PRIVATE
  ${OEC_ROOT}/Source
  ${GUI_BASE_DIR}/Plugins/Headers
  ${JUCE_DIRECTORY}
  ${JUCE_DIRECTORY}/modules)

target_compile_definitions(OEconnect PRIVATE
  OEPLUGIN
  OEC_STATIC   # liboeconnect is linked statically into this DLL (no dllimport)
  "$<$<PLATFORM_ID:Windows>:JUCE_API=__declspec(dllimport)>"
  OEC_PLUGIN_VERSION_MAJOR=${PROJECT_VERSION_MAJOR}
  OEC_PLUGIN_VERSION_MINOR=${PROJECT_VERSION_MINOR}
  OEC_PLUGIN_VERSION_PATCH=${PROJECT_VERSION_PATCH})

target_compile_features(OEconnect PRIVATE cxx_std_17)
target_link_libraries(OEconnect PRIVATE oeconnect libzmq-static cppzmq-static)

if(MSVC)
  if(NOT OPEN_EPHYS_LIB OR NOT EXISTS ${OPEN_EPHYS_LIB})
    message(FATAL_ERROR
      "Set -DOPEN_EPHYS_LIB=<path to open-ephys.lib> from the stage-1 GUI build.")
  endif()
  target_link_libraries(OEconnect PRIVATE ${OPEN_EPHYS_LIB})
  target_compile_options(OEconnect PRIVATE /sdl- /W0 /bigobj)
elseif(LINUX OR (UNIX AND NOT APPLE))
  # PRIVATE is required: the earlier target_link_libraries(OEconnect PRIVATE ...)
  # used the keyword signature, and CMake forbids mixing it with the plain form.
  target_link_libraries(OEconnect PRIVATE GL X11 Xext Xinerama asound dl freetype pthread rt)
  set_property(TARGET OEconnect APPEND_STRING PROPERTY LINK_FLAGS
    "-fvisibility=hidden -fPIC -rdynamic")
  target_compile_options(OEconnect PRIVATE -fPIC -rdynamic -O3)
elseif(APPLE)
  set_target_properties(OEconnect PROPERTIES BUNDLE TRUE BUNDLE_EXTENSION "bundle")
  set_property(TARGET OEconnect APPEND_STRING PROPERTY LINK_FLAGS
    "-fPIC -rdynamic -undefined dynamic_lookup")
  target_link_libraries(OEconnect PRIVATE dl)
endif()
