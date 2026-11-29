# vita/dmrprobe: "Shepherd DMR Probe" (SHPP00008, kit 14.2 track gpu; kit 15 fixes: rebuilt -- the music / notification checks, killMiniApps 0
# first; the grow imported statically as in 14.2, DMR's documented form): sceAppMgrGrowMemory through the DMR kernel plugin at the play apps'
# budget (ATTRIBUTE2=12). Configure with a path without spaces (build.sh does all of it). The plugin is never built, linked or shipped here.
cmake_minimum_required(VERSION 3.16)
if(NOT DEFINED CMAKE_TOOLCHAIN_FILE)
  if(DEFINED ENV{VITASDK})
    set(CMAKE_TOOLCHAIN_FILE "$ENV{VITASDK}/share/vita.toolchain.cmake" CACHE PATH "toolchain file")
  else()
    message(FATAL_ERROR "Please define VITASDK to point to your SDK path!")
  endif()
endif()
project(shepherd_dmrprobe C)
include("${VITASDK}/share/vita.cmake" REQUIRED)

set(VITA_APP_NAME "Shepherd DMR Probe")
set(VITA_TITLEID  "SHPP00008")
set(VITA_VERSION  "01.10")
set(VITA_MKSFOEX_FLAGS "-d ATTRIBUTE2=12" CACHE STRING "vita-mksfoex flags" FORCE)   # the play apps' budget: +109 MiB main RAM (365 MiB)
if(NOT DEFINED DMRPROBE_BUILD)
  set(DMRPROBE_BUILD "dev")
endif()
set(CMAKE_C_FLAGS "${CMAKE_C_FLAGS} -std=gnu11 -O2 -Wall -Wextra -Wno-unused-parameter")
set(SAMPLES_COMMON "$ENV{VITASDK}/share/gcc-arm-vita-eabi/samples/common")

add_executable(shepherd_dmrprobe src/main.c plugincheck/plugincheck.c ${SAMPLES_COMMON}/debugScreen.c)
target_include_directories(shepherd_dmrprobe PRIVATE "${CMAKE_SOURCE_DIR}/plugincheck" ${SAMPLES_COMMON})
target_compile_definitions(shepherd_dmrprobe PRIVATE DMRPROBE_BUILD="${DMRPROBE_BUILD}")
target_link_options(shepherd_dmrprobe PRIVATE -Wl,--undefined=_newlib_heap_size_user)
target_link_libraries(shepherd_dmrprobe
  SceNotificationUtil_stub SceSysmodule_stub SceAppMgr_stub SceCtrl_stub SceDisplay_stub SceIofilemgr_stub SceKernelModulemgr_stub SceVshBridge_stub ScePower_stub
  SceRtc_stub SceKernelThreadMgr_stub SceProcessmgr_stub SceSysmem_stub SceLibKernel_stub)

# UNSAFE: reading ur0:tai/ and the SceVshBridge kernel module search need it (as the plugin check probe). Nothing is written outside
# ux0:data/shepherd-probes.
vita_create_self(eboot.bin shepherd_dmrprobe UNSAFE)
# (the icon copied into the build dir: vita_create_vpk's FILE path must not hold spaces, and the source tree's may)
configure_file("${CMAKE_SOURCE_DIR}/sce_sys/icon0.png" "${CMAKE_BINARY_DIR}/icon0.png" COPYONLY)
vita_create_vpk(shepherd_dmrprobe.vpk ${VITA_TITLEID} eboot.bin
  VERSION ${VITA_VERSION}
  NAME ${VITA_APP_NAME}
  FILE ${CMAKE_BINARY_DIR}/icon0.png sce_sys/icon0.png)
