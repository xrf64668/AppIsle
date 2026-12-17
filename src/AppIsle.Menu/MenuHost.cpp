#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shlobj.h>
#include <wrl/client.h>
#include <string>
using Microsoft::WRL::ComPtr;

// Keep the sparse identity separate from the main WinUI process so it can be removed while AppIsle is open.
static bool check(HMODULE dll,PCWSTR exe)
{
    using GetFactory=HRESULT(STDAPICALLTYPE*)(REFCLSID,REFIID,void**);
    auto factoryProc=reinterpret_cast<GetFactory>(GetProcAddress(dll,"DllGetClassObject"));
    CLSID id{};
    ComPtr<IClassFactory> factory;
    ComPtr<IExplorerCommand> command;
    if(!factoryProc || FAILED(CLSIDFromString(L"{75391F26-B876-49D3-985C-4776B11B85EF}",&id)) ||
        FAILED(factoryProc(id,IID_PPV_ARGS(&factory))) || FAILED(factory->CreateInstance(nullptr,IID_PPV_ARGS(&command))))return false;
    PWSTR title=nullptr;
    bool valid=SUCCEEDED(command->GetTitle(nullptr,&title)) && title && wcscmp(title,L"使用归屿安装")==0;
    CoTaskMemFree(title);
    for(auto path:{std::wstring(exe),std::wstring(exe).substr(0,std::wstring(exe).rfind(L'\\')+1)+L"AppIsle.Menu.dll"})
    {
        ComPtr<IShellItem> item;
        ComPtr<IShellItemArray> items;
        EXPCMDSTATE state{};
        if(FAILED(SHCreateItemFromParsingName(path.c_str(),nullptr,IID_PPV_ARGS(&item))) ||
           FAILED(SHCreateShellItemArrayFromShellItem(item.Get(),IID_PPV_ARGS(&items))) ||
           FAILED(command->GetState(items.Get(),FALSE,&state)) || state!=(path==exe?ECS_ENABLED:ECS_HIDDEN))return false;
    }
    return valid;
}

int WINAPI wWinMain(HINSTANCE,HINSTANCE,PWSTR args,int)
{
    if(wcscmp(args,L"--self-test")!=0)return 0;
    if(FAILED(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED)))return 1;
    wchar_t path[32768]{};
    GetModuleFileNameW(nullptr,path,ARRAYSIZE(path));
    auto dll=LoadLibraryExW(L"AppIsle.Menu.dll",nullptr,LOAD_LIBRARY_SEARCH_APPLICATION_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    bool passed=dll && check(dll,path);
    if(dll)FreeLibrary(dll);
    CoUninitialize();
    return passed?0:1;
}
