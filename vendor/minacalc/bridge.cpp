#include <algorithm>
#include <array>
#include <cassert>
#include <cmath>
#include <cstring>
#include <memory>
#include <sstream>
#include <string>
#include <vector>
#include "MinaCalc.h"
#include "MinaCalcHelpers.h"

#ifdef _WIN32
#define JATO_API extern "C" __declspec(dllexport)
#else
#define JATO_API extern "C" __attribute__((visibility("default")))
#endif

JATO_API int jato_msd(const unsigned* masks, const float* times, int count, float* overall)
{
    if (!overall || count < 0 || (count && (!masks || !times))) return 1;
    *overall = 0;
    try {
        std::vector<NoteInfo> rows;
        rows.reserve(count);
        for (int i = 0; i < count; ++i) {
            if (!masks[i] || masks[i] > 15 || !std::isfinite(times[i]) || times[i] < 0
                || (i && times[i] <= times[i - 1])) return 2;
            rows.push_back({masks[i], times[i]});
        }
        if (count <= 1) return 0;
        // Upstream retains thread-local pattern state referencing Calc. Calc must live just as long.
        thread_local Calc calc;
        calc.ssr = false; // MSD (93% goal), without the score-specific SSR cap.
        calc.debugmode = false;
        calc.loadparams = false; // Always use this version's bundled defaults, independent of local Etterna files.
        const auto values = calc.CalcMain(rows, 1.0f, default_score_goal);
        if (values.empty() || !std::isfinite(values[0]) || values[0] < 0) return 3;
        *overall = values[0];
        return 0;
    } catch (...) { return 4; }
}

JATO_API int jato_calc_version() { return GetCalcVersion(); }
