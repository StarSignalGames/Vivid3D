#include  <windows.h>
#include <string>
#include <iostream>

int main(int argc, char* argv[])
{
    std::cout << "[StartPlayer Launcher] Starting launcher..." << std::endl;

    // 1. Get path to current executable
    wchar_t currentExePath[MAX_PATH];
    GetModuleFileNameW(NULL, currentExePath, MAX_PATH);

    std::wstring pathStr(currentExePath);
    size_t lastSlash = pathStr.find_last_of(L"\\/");
    if (lastSlash == std::wstring::npos) 
    {
        std::cerr << "[StartPlayer Launcher] ERROR: Could not find last slash in executable path." << std::endl;
        std::cout << "Press enter to exit..." << std::endl;
        std::cin.get();
        return 1;
    }
    
    std::wstring rootDir = pathStr.substr(0, lastSlash);
    std::wcout << L"[StartPlayer Launcher] Resolved root directory: " << rootDir << std::endl;

    // 2. Set target to game/bin/GamePlayer.exe
    std::wstring playerPath = rootDir + L"\\game\\bin\\GamePlayer.exe";
    std::wcout << L"[StartPlayer Launcher] Target player path: " << playerPath << std::endl;

    // Check if the target executable exists
    DWORD fileAttr = GetFileAttributesW(playerPath.c_str());
    if (fileAttr == INVALID_FILE_ATTRIBUTES || (fileAttr & FILE_ATTRIBUTE_DIRECTORY))
    {
        std::wcerr << L"[StartPlayer Launcher] ERROR: Target player executable not found at: " << playerPath << std::endl;
        std::cout << "Press enter to exit..." << std::endl;
        std::cin.get();
        return 1;
    }

    // 2.5 Read settings.info from the root folder if available
    int width = 1920;
    int height = 1080;
    int fullscreen = 1;

    std::wstring settingsPath = rootDir + L"\\settings.info";
    FILE* file = nullptr;
    if (_wfopen_s(&file, settingsPath.c_str(), L"r") == 0 && file != nullptr)
    {
        char line[256];
        while (fgets(line, sizeof(line), file))
        {
            int val = 0;
            if (sscanf_s(line, "width=%d", &val) == 1)
            {
                width = val;
            }
            else if (sscanf_s(line, "height=%d", &val) == 1)
            {
                height = val;
            }
            else if (sscanf_s(line, "fullscreen=%d", &val) == 1)
            {
                fullscreen = val;
            }
        }
        fclose(file);
    }

    // 3. Set up startup structures
    STARTUPINFOW startupInfo;
    PROCESS_INFORMATION processInfo;
    ZeroMemory(&startupInfo, sizeof(startupInfo));
    startupInfo.cb = sizeof(startupInfo);
    ZeroMemory(&processInfo, sizeof(processInfo));

    // Construct command line arguments (forwarding parameters if any)
    std::wstring cmdLine = L"\"" + playerPath + L"\"";
    cmdLine += L" -width " + std::to_wstring(width);
    cmdLine += L" -height " + std::to_wstring(height);
    if (fullscreen == 1)
    {
        cmdLine += L" -fullscreen";
    }
    else
    {
        cmdLine += L" -windowed";
    }

    for (int i = 1; i < argc; ++i)
    {
        std::string argStr(argv[i]);
        std::wstring wArgStr(argStr.begin(), argStr.end());
        cmdLine += L" " + wArgStr;
    }

    std::wcout << L"[StartPlayer Launcher] Launching: " << cmdLine << std::endl;

    // Launch player process using CreateProcessW
    BOOL success = CreateProcessW(
        playerPath.c_str(),
        &cmdLine[0],
        NULL,
        NULL,
        FALSE,
        0,
        NULL,
        rootDir.c_str(),
        &startupInfo,
        &processInfo
    );

    if (success)
    {
        std::cout << "[StartPlayer Launcher] Process spawned successfully. Launcher exiting..." << std::endl;
        CloseHandle(processInfo.hProcess);
        CloseHandle(processInfo.hThread);
    }
    else
    {
        DWORD error = GetLastError();
        std::cerr << "[StartPlayer Launcher] ERROR: CreateProcessW failed. Error code: " << error << std::endl;
        std::cout << "Press enter to exit..." << std::endl;
        std::cin.get();
    }
    
    return 0;
}
