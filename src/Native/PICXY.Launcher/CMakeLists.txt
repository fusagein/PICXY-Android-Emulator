add_executable(picxy-launcher WIN32 launcher.cpp)
set_target_properties(picxy-launcher PROPERTIES OUTPUT_NAME "PICXY")
if(MSVC)
    target_compile_options(picxy-launcher PRIVATE /W4 /permissive- /utf-8)
    target_link_libraries(picxy-launcher PRIVATE shell32 user32)
    # Real product metadata + icon so Explorer shows the PICXY icon and a sensible name.
    # Forward slashes on purpose: rc.exe treats a backslash inside a quoted string as an
    # escape sequence, so "…\assets\branding\picxy.ico" would lose the 'a' in \assets.
    set(PICXY_ICON_PATH "${CMAKE_SOURCE_DIR}/assets/branding/picxy.ico")
    if(EXISTS "${CMAKE_SOURCE_DIR}/assets/branding/picxy.ico")
        configure_file(launcher.rc.in "${CMAKE_CURRENT_BINARY_DIR}/launcher.rc" @ONLY)
        target_sources(picxy-launcher PRIVATE "${CMAKE_CURRENT_BINARY_DIR}/launcher.rc")
    endif()
endif()
