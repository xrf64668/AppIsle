#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <wrl/client.h>
#include <string>
#include <new>

using Microsoft::WRL::ComPtr;
static const CLSID MenuId={0x75391f26,0xb876,0x49d3,{0x98,0x5c,0x47,0x76,0xb1,0x1b,0x85,0xef}};
static HMODULE module;
static LONG objects;

BOOL WINAPI DllMain(HINSTANCE instance,DWORD reason,LPVOID)
{
    if(reason==DLL_PROCESS_ATTACH)module=instance;
    return TRUE;
}

template<class T> class Object : public T
{
    LONG refs=1;
public:
    Object(){InterlockedIncrement(&objects);}
    virtual ~Object(){InterlockedDecrement(&objects);}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** result) override
    {
        if(!result)return E_POINTER;
        *result=nullptr;
        if(iid!=IID_IUnknown && iid!=__uuidof(T))return E_NOINTERFACE;
        *result=static_cast<T*>(this);
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override{return InterlockedIncrement(&refs);}
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto count=InterlockedDecrement(&refs);
        if(!count)delete this;
        return count;
    }
};

static bool installer(PCWSTR path)
{
    if(!path || wcslen(path)<4 || path[1]!=L':' || path[2]!=L'\\' || wcspbrk(path,L"\"\n\r"))return false;
    auto extension=wcsrchr(path,L'.');
    if(!extension)return false;
    for(auto type:{L".exe",L".msi",L".msix",L".msixbundle",L".appx",L".appxbundle",L".zip"})
        if(_wcsicmp(type,extension)==0)return true;
    return false;
}

static bool selection(IShellItemArray* items,PWSTR* path)
{
    DWORD count=0;
    ComPtr<IShellItem> item;
    if(!items || FAILED(items->GetCount(&count)) || count!=1 ||
       FAILED(items->GetItemAt(0,&item)) || FAILED(item->GetDisplayName(SIGDN_FILESYSPATH,path)))return false;
    return installer(*path);
}

static std::wstring client()
{
    wchar_t buffer[32768];
    DWORD length=GetModuleFileNameW(module,buffer,ARRAYSIZE(buffer));
    if(!length || length>=ARRAYSIZE(buffer))return {};
    std::wstring path(buffer,length);
    auto sep=path.rfind(L'\\');
    return sep==std::wstring::npos?std::wstring{}:path.substr(0,sep+1)+L"AppIsle.exe";
}

class Command final : public Object<IExplorerCommand>
{
public:
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*,LPWSTR* title) override
    {return SHStrDupW(L"使用归屿安装",title);}
    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*,LPWSTR* icon) override
    {
        *icon=nullptr;
        try
        {
            auto exe=client();
            if(exe.empty())return E_FAIL;
            return SHStrDupW((L"\""+exe+L"\",0").c_str(),icon);
        }
        catch(...){return E_OUTOFMEMORY;}
    }
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*,LPWSTR* text) override
    {return SHStrDupW(L"在归屿中识别安装包并查看安装计划",text);}
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* id) override{*id=MenuId;return S_OK;}
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items,BOOL,EXPCMDSTATE* state) override
    {
        PWSTR path=nullptr;
        *state=selection(items,&path)?ECS_ENABLED:ECS_HIDDEN;
        CoTaskMemFree(path);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items,IBindCtx*) override
    {
        PWSTR path=nullptr;
        HRESULT hr=E_INVALIDARG;
        try
        {
            auto exe=client();
            if(!exe.empty() && selection(items,&path))
            {
                // No shell, no installer execution. Only hand the selected file to AppIsle's passive inspector.
                std::wstring args=L"\""+exe+L"\" --inspect \""+path+L"\"";
                STARTUPINFOW startup{sizeof(STARTUPINFOW)};
                PROCESS_INFORMATION process{};
                if(CreateProcessW(exe.c_str(),args.data(),nullptr,nullptr,FALSE,0,nullptr,nullptr,&startup,&process))
                {
                    CloseHandle(process.hThread);
                    CloseHandle(process.hProcess);
                    hr=S_OK;
                }
                else hr=HRESULT_FROM_WIN32(GetLastError());
            }
        }
        catch(...){hr=E_OUTOFMEMORY;}
        CoTaskMemFree(path);
        return hr;
    }
    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) override{*flags=ECF_DEFAULT;return S_OK;}
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** child) override{*child=nullptr;return E_NOTIMPL;}
};

template<class T> static HRESULT make(REFIID iid,void** result)
{
    auto object=new(std::nothrow) T();
    if(!object)return E_OUTOFMEMORY;
    auto hr=object->QueryInterface(iid,result);
    object->Release();
    return hr;
}

class Factory final : public Object<IClassFactory>
{
public:
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer,REFIID iid,void** result) override
    {return outer?CLASS_E_NOAGGREGATION:make<Command>(iid,result);}
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override
    {
        if(lock)InterlockedIncrement(&objects);else InterlockedDecrement(&objects);
        return S_OK;
    }
};

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid,REFIID iid,void** result)
{return clsid==MenuId?make<Factory>(iid,result):CLASS_E_CLASSNOTAVAILABLE;}

extern "C" HRESULT __stdcall DllCanUnloadNow()
{return InterlockedCompareExchange(&objects,0,0)==0?S_OK:S_FALSE;}
