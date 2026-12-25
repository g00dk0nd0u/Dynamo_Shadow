#include "input.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>

#include <chrono>
#include <cstring>
#include <iomanip>
#include <iostream>
#include <locale>
#include <sstream>

using Microsoft::WRL::ComPtr;

namespace {
void check(HRESULT hr, const char* operation) {
    if (FAILED(hr)) {
        std::ostringstream s;
        s << operation << " failed (HRESULT 0x" << std::hex
          << static_cast<unsigned long>(hr) << ")";
        throw std::runtime_error(s.str());
    }
}

struct Parameters {
    float plane, ox, oy, spacing;
    std::uint32_t vertex_count, triangle_count, sample_count, nx;
    std::uint32_t ny, padding[3];
};
static_assert(sizeof(Parameters) == 48, "constant buffer layout");
static_assert(sizeof(shadow::Float4) == 16 && sizeof(shadow::UInt4) == 16, "buffer layout");

ComPtr<ID3D11Buffer> buffer(ID3D11Device* device, UINT bytes, UINT stride,
                            UINT bind, const void* data) {
    D3D11_BUFFER_DESC desc{};
    desc.ByteWidth = bytes;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = bind;
    desc.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
    desc.StructureByteStride = stride;
    D3D11_SUBRESOURCE_DATA initial{};
    initial.pSysMem = data;
    ComPtr<ID3D11Buffer> result;
    check(device->CreateBuffer(&desc, data ? &initial : nullptr, &result), "CreateBuffer");
    return result;
}

ComPtr<ID3D11ShaderResourceView> srv(ID3D11Device* device, ID3D11Buffer* b, UINT count) {
    D3D11_SHADER_RESOURCE_VIEW_DESC desc{};
    desc.Format = DXGI_FORMAT_UNKNOWN;
    desc.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
    desc.Buffer.NumElements = count;
    ComPtr<ID3D11ShaderResourceView> view;
    check(device->CreateShaderResourceView(b, &desc, &view), "CreateShaderResourceView");
    return view;
}

ComPtr<ID3D11UnorderedAccessView> uav(ID3D11Device* device, ID3D11Buffer* b, UINT count) {
    D3D11_UNORDERED_ACCESS_VIEW_DESC desc{};
    desc.Format = DXGI_FORMAT_UNKNOWN;
    desc.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
    desc.Buffer.NumElements = count;
    ComPtr<ID3D11UnorderedAccessView> view;
    check(device->CreateUnorderedAccessView(b, &desc, &view), "CreateUnorderedAccessView");
    return view;
}

ComPtr<ID3D11Buffer> staging(ID3D11Device* device, UINT bytes) {
    D3D11_BUFFER_DESC desc{};
    desc.ByteWidth = bytes;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Buffer> result;
    check(device->CreateBuffer(&desc, nullptr, &result), "CreateBuffer staging");
    return result;
}

struct Mapping {
    ID3D11DeviceContext* context;
    ID3D11Buffer* resource;
    D3D11_MAPPED_SUBRESOURCE mapped{};
    Mapping(ID3D11DeviceContext* c, ID3D11Buffer* b) : context(c), resource(b) {
        check(context->Map(resource, 0, D3D11_MAP_READ, 0, &mapped), "Map");
    }
    ~Mapping() { context->Unmap(resource, 0); }
    Mapping(const Mapping&) = delete;
    Mapping& operator=(const Mapping&) = delete;
};

void run(const shadow::Input& input, const wchar_t* shader_path) {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    D3D_FEATURE_LEVEL requested = D3D_FEATURE_LEVEL_11_0, actual{};
    check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, &requested, 1,
                            D3D11_SDK_VERSION, &device, &actual, &context),
          "D3D11CreateDevice hardware feature level 11_0");
    ComPtr<IDXGIDevice> dxgi_device;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIAdapter1> adapter1;
    check(device.As(&dxgi_device), "Query IDXGIDevice");
    check(dxgi_device->GetAdapter(&adapter), "GetAdapter");
    check(adapter.As(&adapter1), "Query IDXGIAdapter1");
    DXGI_ADAPTER_DESC1 adapter_desc{};
    check(adapter1->GetDesc1(&adapter_desc), "GetDesc1");
    if (adapter_desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE)
        throw std::runtime_error("software adapter rejected");

    ComPtr<ID3DBlob> code, errors;
    const HRESULT compiled = D3DCompileFromFile(shader_path, nullptr, nullptr, "CSMain", "cs_5_0",
                                                D3DCOMPILE_ENABLE_STRICTNESS, 0, &code, &errors);
    if (FAILED(compiled)) {
        if (errors) std::cerr.write(static_cast<const char*>(errors->GetBufferPointer()),
                                   static_cast<std::streamsize>(errors->GetBufferSize()));
        check(compiled, "D3DCompileFromFile");
    }
    ComPtr<ID3D11ComputeShader> shader;
    check(device->CreateComputeShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader),
          "CreateComputeShader");
    using Clock = std::chrono::steady_clock;
    const auto upload_begin = Clock::now();
    const UINT nv = static_cast<UINT>(input.vertices.size()), nt = static_cast<UINT>(input.triangles.size());
    const UINT ns = static_cast<UINT>(input.samples.size()), points = input.nx * input.ny;
    const UINT mask_count = points * ns;
    auto vb = buffer(device.Get(), nv * 16, 16, D3D11_BIND_SHADER_RESOURCE, input.vertices.data());
    auto tb = buffer(device.Get(), nt * 16, 16, D3D11_BIND_SHADER_RESOURCE, input.triangles.data());
    auto sb = buffer(device.Get(), ns * 16, 16, D3D11_BIND_SHADER_RESOURCE, input.samples.data());
    auto mb = buffer(device.Get(), mask_count * 4, 4, D3D11_BIND_UNORDERED_ACCESS, nullptr);
    auto db = buffer(device.Get(), points * 4, 4, D3D11_BIND_UNORDERED_ACCESS, nullptr);
    auto vs = srv(device.Get(), vb.Get(), nv), ts = srv(device.Get(), tb.Get(), nt);
    auto ss = srv(device.Get(), sb.Get(), ns);
    auto mu = uav(device.Get(), mb.Get(), mask_count), du = uav(device.Get(), db.Get(), points);
    Parameters p{input.plane, input.ox, input.oy, input.spacing, nv, nt, ns, input.nx, input.ny, {0, 0, 0}};
    D3D11_BUFFER_DESC cd{};
    cd.ByteWidth = sizeof(p); cd.Usage = D3D11_USAGE_DEFAULT; cd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    D3D11_SUBRESOURCE_DATA ci{}; ci.pSysMem = &p;
    ComPtr<ID3D11Buffer> constants;
    check(device->CreateBuffer(&cd, &ci, &constants), "CreateBuffer constants");
    auto masks_read = staging(device.Get(), mask_count * 4);
    auto durations_read = staging(device.Get(), points * 4);
    ID3D11ShaderResourceView* srvs[] = {vs.Get(), ts.Get(), ss.Get()};
    ID3D11UnorderedAccessView* uavs[] = {mu.Get(), du.Get()};
    ID3D11Buffer* cb[] = {constants.Get()};
    ComPtr<ID3D11Query> disjoint, start_query, end_query;
    D3D11_QUERY_DESC query_desc{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
    bool have_queries = SUCCEEDED(device->CreateQuery(&query_desc, &disjoint));
    query_desc.Query = D3D11_QUERY_TIMESTAMP;
    have_queries = have_queries && SUCCEEDED(device->CreateQuery(&query_desc, &start_query));
    have_queries = have_queries && SUCCEEDED(device->CreateQuery(&query_desc, &end_query));
    context->CSSetShader(shader.Get(), nullptr, 0);
    context->CSSetShaderResources(0, 3, srvs);
    context->CSSetUnorderedAccessViews(0, 2, uavs, nullptr);
    context->CSSetConstantBuffers(0, 1, cb);
    const auto upload_end = Clock::now();
    if (have_queries) {
        context->Begin(disjoint.Get());
        context->End(start_query.Get());
    }
    context->Dispatch((points + 63) / 64, 1, 1);
    if (have_queries) {
        context->End(end_query.Get());
        context->End(disjoint.Get());
    }
    const auto readback_begin = Clock::now();
    ID3D11UnorderedAccessView* null_uavs[] = {nullptr, nullptr};
    context->CSSetUnorderedAccessViews(0, 2, null_uavs, nullptr);
    context->CopyResource(masks_read.Get(), mb.Get());
    context->CopyResource(durations_read.Get(), db.Get());
    Mapping masks(context.Get(), masks_read.Get());
    Mapping durations(context.Get(), durations_read.Get());
    const auto readback_end = Clock::now();
    check(device->GetDeviceRemovedReason(), "GPU execution");
    D3D11_QUERY_DATA_TIMESTAMP_DISJOINT timing{};
    UINT64 gpu_start = 0, gpu_end = 0;
    const bool gpu_timing = have_queries &&
        context->GetData(disjoint.Get(), &timing, sizeof(timing), D3D11_ASYNC_GETDATA_DONOTFLUSH) == S_OK &&
        context->GetData(start_query.Get(), &gpu_start, sizeof(gpu_start), D3D11_ASYNC_GETDATA_DONOTFLUSH) == S_OK &&
        context->GetData(end_query.Get(), &gpu_end, sizeof(gpu_end), D3D11_ASYNC_GETDATA_DONOTFLUSH) == S_OK &&
        !timing.Disjoint && timing.Frequency && gpu_end >= gpu_start;
    const auto* m = static_cast<const std::uint32_t*>(masks.mapped.pData);
    const auto* d = static_cast<const float*>(durations.mapped.pData);
    for (UINT i = 0; i < mask_count; ++i)
        if (m[i] > 1) throw std::runtime_error("invalid GPU mask");
    for (UINT i = 0; i < points; ++i)
        if (!std::isfinite(d[i]) || d[i] < 0) throw std::runtime_error("invalid GPU duration");
    std::cout << "OK " << input.nx << ' ' << input.ny << ' ' << ns << '\n';
    for (UINT s = 0; s < ns; ++s) {
        for (UINT i = 0; i < points; ++i) std::cout << (i ? " " : "") << m[s * points + i];
        std::cout << '\n';
    }
    std::cout << std::setprecision(std::numeric_limits<float>::max_digits10);
    for (UINT i = 0; i < points; ++i) std::cout << (i ? " " : "") << d[i];
    std::cout << '\n';
    if (!std::cout) throw std::runtime_error("stdout write failure");
    const auto milliseconds = [](Clock::duration d) {
        return std::chrono::duration<double, std::milli>(d).count();
    };
    std::ostringstream metrics;
    metrics.imbue(std::locale::classic());
    metrics << std::setprecision(9) << "TIMING {\"upload_setup_cpu_ms\":"
            << milliseconds(upload_end - upload_begin) << ",\"dispatch_gpu_ms\":";
    if (gpu_timing) metrics << (double(gpu_end - gpu_start) * 1000.0 / double(timing.Frequency));
    else metrics << "null";
    metrics << ",\"readback_cpu_ms\":" << milliseconds(readback_end - readback_begin) << "}\n";
    std::cerr << metrics.str();
}
}

int wmain(int argc, wchar_t** argv) {
    try {
        if (argc != 2) throw std::runtime_error("usage: d3d11_shadow_poc.exe path-to-shadow.hlsl");
        std::cin.imbue(std::locale::classic());
        std::cout.imbue(std::locale::classic());
        const auto input = shadow::read(std::cin);
        run(input, argv[1]);
        return 0;
    } catch (const std::exception& e) {
        std::cerr << "ERROR: " << e.what() << '\n';
        return 1;
    }
}
