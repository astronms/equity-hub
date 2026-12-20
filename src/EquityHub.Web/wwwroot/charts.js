const palette = ['#0d9488', '#6575e8', '#eaa34b', '#56b2db', '#ae80db', '#e27488', '#7da65b'];
const comparisonColors = [...palette, '#ab6a38'];
const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' });
const ticks = new Intl.NumberFormat('pl-PL', { maximumFractionDigits: 2, notation: 'compact' });
const percent = new Intl.NumberFormat('pl-PL', { style: 'percent', maximumFractionDigits: 2 });
const dateFormat = options => new Intl.DateTimeFormat('pl-PL', { timeZone: 'UTC', ...options });
const day = dateFormat({ day: 'numeric', month: 'short' });
const datedDay = dateFormat({ day: 'numeric', month: 'short', year: '2-digit' });
const fullDay = dateFormat({ day: 'numeric', month: 'long', year: 'numeric' });
const month = dateFormat({ month: 'short', year: 'numeric' });
const fullMonth = dateFormat({ month: 'long', year: 'numeric' });

// The DOM can already be gone by the time Blazor disposes the component on the server.
class EquityChart extends HTMLElement {
    draw(options) {
        if (!this.chart) {
            this.chart = echarts.init(this);
            this.observer = new ResizeObserver(() => {
                if (this.chart && (this.clientWidth !== this.chart.getWidth() || this.clientHeight !== this.chart.getHeight())) {
                    this.chart.resize();
                }
            });
            this.observer.observe(this);
        }
        this.chart.setOption(options, { notMerge: true });
    }

    disconnectedCallback() {
        this.observer?.disconnect();
        this.chart?.dispose();
        this.chart = null;
    }
}
customElements.define('equity-chart', EquityChart);

export function render(host, kind, data, dark, baseline) {
    if (!host?.isConnected) return;
    const style = getComputedStyle(host);
    const color = key => style.getPropertyValue(`--${key}`).trim();
    const ink = color('ink'), muted = color('muted'), line = color('line'), surface = color('surface');
    const options = {
        animation: false,
        textStyle: { fontFamily: style.fontFamily, color: ink },
        tooltip: {
            // Canvas text keeps imported instrument names out of the HTML parser.
            renderMode: 'richText', confine: true, padding: [10, 14],
            backgroundColor: surface, borderColor: line, borderWidth: 1,
            textStyle: { color: ink, fontSize: 13, lineHeight: 21 }
        }
    };
    if (kind === 'allocation') {
        allocation(options, data, ink, muted, host.clientHeight);
    } else {
        options.legend = {
            bottom: 0, itemGap: 18, itemWidth: 20, itemHeight: 9, selectedMode: false,
            textStyle: { color: muted, fontSize: 12 }
        };
        options.grid = { top: 16, bottom: 46, left: 4, right: 6, outerBoundsMode: 'same' };
        options.xAxis = {
            type: 'category', axisTick: { show: false }, axisLine: { lineStyle: { color: line }, onZero: false },
            axisLabel: { color: muted, hideOverlap: true, margin: 12 }
        };
        options.yAxis = {
            type: 'value', splitNumber: 4, minInterval: 0.01,
            axisLabel: { color: muted, formatter: n => `${ticks.format(n)} zł` },
            splitLine: { lineStyle: { type: 'dashed', color: line } }
        };
        options.tooltip.trigger = 'axis';
        if (kind === 'history') history(options, data, dark, surface, baseline);
        else if (kind === 'comparison') comparison(options, data, dark, muted);
        else dividends(options, data, dark);
    }
    host.draw(options);
}

function comparison(options, { dates, contributions, lines }, dark, muted) {
    options.legend.type = 'scroll';
    options.legend.selectedMode = true;
    options.legend.pageTextStyle = { color: muted };
    options.legend.pageIconColor = muted;
    options.xAxis.data = dates;
    options.xAxis.boundaryGap = false;
    options.xAxis.axisLabel.formatter = date => datedDay.format(Date.parse(date));
    options.yAxis.scale = true;
    options.tooltip.formatter = items => {
        if (!items.length) return '';
        const date = fullDay.format(Date.parse(dates[items[0].dataIndex]));
        return [date, ...items.map(item => `${item.marker} ${item.seriesName}: ${item.value == null ? 'brak wyceny' : money.format(item.value)}`)].join('\\n');
    };
    options.series = lines.map(({ name, values }, i) => ({
        name, type: 'line', data: values, symbol: 'circle', showSymbol: false,
        color: i === 0 && dark ? '#2dd4bf' : comparisonColors[i], z: i === 0 ? 4 : 2,
        lineStyle: { width: i === 0 ? 3 : 2 }, emphasis: { focus: 'series' },
        connectNulls: false
    }));
    options.series.push({
        name: 'Suma wpłat', type: 'line', data: contributions, step: 'end', color: muted,
        showSymbol: false, lineStyle: { width: 1.5, type: 'dashed' }
    });
}

function history(options, points, dark, surface, baseline) {
    const teal = dark ? '#2dd4bf' : palette[0];
    const blue = dark ? '#94a8da' : '#7185b7';
    options.legend.show = true;
    const dates = points.map(p => p.date);
    const axisDate = dates[0].slice(0, 4) === dates.at(-1).slice(0, 4) ? day : datedDay;
    options.xAxis.data = dates;
    options.xAxis.boundaryGap = false;
    options.xAxis.axisLabel.formatter = date => axisDate.format(Date.parse(date));
    options.yAxis.scale = true;
    options.tooltip.axisPointer = { type: 'line', lineStyle: { color: blue, type: 'dashed' } };
    options.tooltip.formatter = items => {
        const point = points[items[0].dataIndex];
        const value = point.valuePln == null ? 'brak wyceny' : money.format(point.valuePln);
        return `${fullDay.format(Date.parse(point.date))}\nWartość portfela: ${value}\n${baseline}: ${money.format(point.netContributionsPln)}`;
    };

    // Keep dense daily series clean without losing single valuations between gaps.
    const markers = [];
    points.forEach((point, index) => {
        if (point.valuePln != null && (index === points.length - 1 ||
            (points[index - 1]?.valuePln == null && points[index + 1]?.valuePln == null))) {
            markers.push({ coord: [index, point.valuePln] });
        }
    });
    options.series = [
        {
            name: 'Wartość portfela', type: 'line', color: teal, z: 3,
            data: points.map(p => p.valuePln), smooth: 0.2, smoothMonotone: 'x', connectNulls: false,
            symbol: 'circle', showSymbol: false, lineStyle: { width: 3 },
            markPoint: {
                data: markers, silent: true, symbol: 'circle', symbolSize: 9, label: { show: false },
                itemStyle: { color: teal, borderColor: surface, borderWidth: 2 }
            },
            areaStyle: {
                origin: 'start', color: new echarts.graphic.LinearGradient(0, 0, 0, 1, [
                    { offset: 0, color: dark ? 'rgba(45,212,191,0.3)' : 'rgba(13,148,136,0.28)' },
                    { offset: 1, color: 'rgba(13,148,136,0.01)' }
                ])
            }
        },
        {
            name: baseline, type: 'line', step: 'end', color: blue, data: points.map(p => p.netContributionsPln),
            lineStyle: { width: 2, type: 'dashed' }, symbol: 'circle', showSymbol: points.length === 1
        }
    ];
}

function allocation(options, data, ink, muted, height) {
    const { slices, total } = data;
    const compact = height < 240;
    options.color = palette;
    options.title = {
        left: 'center', top: 'center', text: ticks.format(total), subtext: 'Wartość · PLN',
        itemGap: 4, textStyle: { fontSize: compact ? 16 : 21, fontWeight: 700, color: ink },
        subtextStyle: { fontSize: compact ? 11 : 13, color: muted }
    };
    options.tooltip.formatter = item => {
        const slice = slices[item.dataIndex];
        const share = slice.weight == null ? '' : ` · ${percent.format(slice.weight)}`;
        return `${slice.label}\n${money.format(slice.valuePln)}${share}`;
    };
    options.series = [{
        type: 'pie', radius: ['65%', '92%'], padAngle: slices.length > 1 ? 1.5 : 0,
        label: { show: false }, stillShowZeroSum: false, itemStyle: { borderRadius: 4 },
        data: slices.map((slice, i) => ({
            name: slice.label, value: slice.valuePln, itemStyle: { color: palette[i % palette.length] }
        }))
    }];
}

function dividends(options, periods, dark) {
    const label = (p, format) => p.month == null ? String(p.year) : format.format(Date.UTC(p.year, p.month - 1));
    options.xAxis.data = periods.map(p => label(p, month));
    options.tooltip.axisPointer = { type: 'shadow' };
    options.tooltip.formatter = items => {
        const index = items[0].dataIndex;
        const period = periods[index];
        return `${label(period, fullMonth)}\nBrutto: ${money.format(period.gross)}\nPodatek: ${money.format(period.tax)}\nNetto: ${money.format(period.net)}`;
    };
    const bar = { type: 'bar', stack: 'gross', barMaxWidth: 44, itemStyle: { borderRadius: 3 } };
    options.series = [
        { ...bar, name: 'Netto', color: dark ? '#2dd4bf' : palette[0], data: periods.map(p => p.net) },
        { ...bar, name: 'Podatek', color: palette[2], data: periods.map(p => p.tax) }
    ];
}
