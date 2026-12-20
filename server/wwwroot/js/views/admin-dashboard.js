/**
 * admin-dashboard.js — Interactive Chart.js & Live Periodic Refresh Script
 * Super Kayyem Admin Dashboard (Modern ES Module Architecture)
 */

// Safe normalization helper to seamlessly handle both camelCase and PascalCase
export function normalizeAnalytics(raw) {
    if (!raw) raw = {};
    const sales = raw.monthlySalesChart || raw.MonthlySalesChart || {};
    const cat = raw.categoryPieChart || raw.CategoryPieChart || {};
    const age = raw.ageGroupComparisonChart || raw.AgeGroupComparisonChart || {};
    const interests = raw.childrenInterestsChart || raw.ChildrenInterestsChart || {};

    return {
        totalStories: raw.totalStories ?? raw.TotalStories ?? 0,
        totalArticles: raw.totalArticles ?? raw.TotalArticles ?? 0,
        totalParentAccounts: raw.totalParentAccounts ?? raw.TotalParentAccounts ?? 0,
        totalRegisteredChildren: raw.totalRegisteredChildren ?? raw.TotalRegisteredChildren ?? 0,
        activePremiumSubscribersCount: raw.activePremiumSubscribersCount ?? raw.ActivePremiumSubscribersCount ?? 0,
        currentMonthSubscriptionRevenue: raw.currentMonthSubscriptionRevenue ?? raw.CurrentMonthSubscriptionRevenue ?? 0,
        lastUpdatedFormatted: raw.lastUpdatedFormatted || raw.LastUpdatedFormatted || '',
        mostPopularChildInterest: raw.mostPopularChildInterest || raw.MostPopularChildInterest || '',
        mostPopulatedAgeGroup: raw.mostPopulatedAgeGroup || raw.MostPopulatedAgeGroup || '',
        monthlySalesChart: {
            labels: sales.labels || sales.Labels || [],
            storiesSoldCounts: sales.storiesSoldCounts || sales.StoriesSoldCounts || [],
            revenueAmounts: sales.revenueAmounts || sales.RevenueAmounts || [],
            subscriptionRevenueAmounts: sales.subscriptionRevenueAmounts || sales.SubscriptionRevenueAmounts || [],
            currentMonthTotalSalesCount: sales.currentMonthTotalSalesCount ?? sales.CurrentMonthTotalSalesCount ?? 0,
            currentMonthStorySalesRevenue: sales.currentMonthStorySalesRevenue ?? sales.CurrentMonthStorySalesRevenue ?? 0,
            currentMonthSubscriptionRevenue: sales.currentMonthSubscriptionRevenue ?? sales.CurrentMonthSubscriptionRevenue ?? 0,
            currentMonthTotalRevenue: sales.currentMonthTotalRevenue ?? sales.CurrentMonthTotalRevenue ?? 0
        },
        categoryPieChart: {
            labels: cat.labels || cat.Labels || [],
            counts: cat.counts || cat.Counts || []
        },
        ageGroupComparisonChart: {
            labels: age.labels || age.Labels || ['4 - 6 سنوات', '6 - 8 سنوات', '8 - 10 سنوات'],
            storyCounts: age.storyCounts || age.StoryCounts || [],
            childCounts: age.childCounts || age.ChildCounts || []
        },
        childrenInterestsChart: {
            labels: interests.labels || interests.Labels || [],
            childInterestCounts: interests.childInterestCounts || interests.ChildInterestCounts || [],
            availableStoriesCounts: interests.availableStoriesCounts || interests.AvailableStoriesCounts || []
        }
    };
}

// Global reference to active Chart.js instances
window.superKayyemCharts = {
    salesChart: null,
    categoryChart: null,
    ageChart: null,
    interestsChart: null
};

const CHART_FONT = {
    family: "'Tajawal', 'Cairo', sans-serif",
    size: 12
};

export function initCharts(rawData) {
    if (typeof Chart === 'undefined') {
        console.warn('Chart.js library is not loaded yet');
        return;
    }

    const data = normalizeAnalytics(rawData);

    // 1. Chart 1: Monthly Story Sales Line Chart
    try {
        const ctxSales = document.getElementById('monthlySalesChart');
        if (ctxSales) {
            if (window.superKayyemCharts.salesChart) window.superKayyemCharts.salesChart.destroy();
            window.superKayyemCharts.salesChart = new Chart(ctxSales, {
                type: 'line',
                data: {
                    labels: data.monthlySalesChart.labels,
                    datasets: [
                        {
                            label: 'عدد القصص المباعة',
                            data: data.monthlySalesChart.storiesSoldCounts,
                            borderColor: '#f59e0b',
                            backgroundColor: 'rgba(245, 158, 11, 0.15)',
                            fill: true,
                            tension: 0.35,
                            borderWidth: 3,
                            pointBackgroundColor: '#f59e0b',
                            pointBorderColor: '#ffffff',
                            pointHoverRadius: 7,
                            pointRadius: 5,
                            yAxisID: 'y'
                        },
                        {
                            label: 'إيرادات القصص (ج.م)',
                            data: data.monthlySalesChart.revenueAmounts,
                            borderColor: '#0ea5e9',
                            backgroundColor: 'rgba(14, 165, 233, 0.08)',
                            borderDash: [5, 5],
                            fill: false,
                            tension: 0.35,
                            borderWidth: 2,
                            pointBackgroundColor: '#0ea5e9',
                            pointBorderColor: '#ffffff',
                            pointHoverRadius: 6,
                            pointRadius: 4,
                            yAxisID: 'y1'
                        },
                        {
                            label: 'إيرادات الاشتراكات (ج.م)',
                            data: data.monthlySalesChart.subscriptionRevenueAmounts,
                            borderColor: '#10b981',
                            backgroundColor: 'rgba(16, 185, 129, 0.08)',
                            borderDash: [3, 3],
                            fill: false,
                            tension: 0.35,
                            borderWidth: 2,
                            pointBackgroundColor: '#10b981',
                            pointBorderColor: '#ffffff',
                            pointHoverRadius: 6,
                            pointRadius: 4,
                            yAxisID: 'y1'
                        }
                    ]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    interaction: {
                        mode: 'index',
                        intersect: false
                    },
                    plugins: {
                        legend: {
                            labels: {
                                color: '#e2e8f0',
                                font: CHART_FONT
                            }
                        },
                        tooltip: {
                            rtl: true,
                            backgroundColor: '#0f172a',
                            borderColor: '#334155',
                            borderWidth: 1,
                            titleFont: CHART_FONT,
                            bodyFont: CHART_FONT
                        }
                    },
                    scales: {
                        x: {
                            ticks: { color: '#94a3b8', font: CHART_FONT },
                            grid: { color: 'rgba(148, 163, 184, 0.08)' }
                        },
                        y: {
                            type: 'linear',
                            display: true,
                            position: 'right',
                            title: { display: true, text: 'القصص المباعة', color: '#f59e0b', font: CHART_FONT },
                            ticks: {
                                color: '#94a3b8',
                                font: CHART_FONT,
                                stepSize: 1
                            },
                            grid: { color: 'rgba(148, 163, 184, 0.08)' }
                        },
                        y1: {
                            type: 'linear',
                            display: true,
                            position: 'left',
                            title: { display: true, text: 'الإيراد (ج.م)', color: '#0ea5e9', font: CHART_FONT },
                            ticks: {
                                color: '#94a3b8',
                                font: CHART_FONT,
                                callback: val => val + ' ج.م'
                            },
                            grid: { drawOnChartArea: false }
                        }
                    }
                }
            });
        }
    } catch (err) {
        console.error('Failed to init sales chart:', err);
    }

    // 2. Chart 2: Category Pie / Doughnut Chart
    try {
        const ctxCat = document.getElementById('categoryPieChart');
        if (ctxCat) {
            if (window.superKayyemCharts.categoryChart) window.superKayyemCharts.categoryChart.destroy();
            window.superKayyemCharts.categoryChart = new Chart(ctxCat, {
                type: 'doughnut',
                data: {
                    labels: data.categoryPieChart.labels,
                    datasets: [{
                        data: data.categoryPieChart.counts,
                        backgroundColor: [
                            '#f59e0b', '#0ea5e9', '#10b981', '#6366f1',
                            '#f43f5e', '#8b5cf6', '#14b8a6', '#ec4899'
                        ],
                        borderColor: '#1e293b',
                        borderWidth: 2,
                        hoverOffset: 8
                    }]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: {
                            position: 'right',
                            rtl: true,
                            labels: {
                                color: '#e2e8f0',
                                font: CHART_FONT,
                                boxWidth: 14,
                                padding: 12
                            }
                        },
                        tooltip: {
                            rtl: true,
                            backgroundColor: '#0f172a',
                            borderColor: '#334155',
                            borderWidth: 1,
                            titleFont: CHART_FONT,
                            bodyFont: CHART_FONT,
                            callbacks: {
                                label: ctx => ` ${ctx.label}: ${ctx.raw} قصة (${((ctx.raw / (data.totalStories || 1)) * 100).toFixed(0)}%)`
                            }
                        }
                    }
                }
            });
        }
    } catch (err) {
        console.error('Failed to init category chart:', err);
    }

    // 3. Chart 3: Age Group Alignment Histogram / Grouped Bar
    try {
        const ctxAge = document.getElementById('ageGroupComparisonChart');
        if (ctxAge) {
            if (window.superKayyemCharts.ageChart) window.superKayyemCharts.ageChart.destroy();
            window.superKayyemCharts.ageChart = new Chart(ctxAge, {
                type: 'bar',
                data: {
                    labels: data.ageGroupComparisonChart.labels,
                    datasets: [
                        {
                            label: 'القصص المتوفرة',
                            data: data.ageGroupComparisonChart.storyCounts,
                            backgroundColor: '#10b981',
                            borderRadius: 6
                        },
                        {
                            label: 'الأطفال المسجلون',
                            data: data.ageGroupComparisonChart.childCounts,
                            backgroundColor: '#6366f1',
                            borderRadius: 6
                        }
                    ]
                },
                options: {
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: {
                            labels: { color: '#e2e8f0', font: CHART_FONT }
                        },
                        tooltip: {
                            rtl: true,
                            backgroundColor: '#0f172a',
                            borderColor: '#334155',
                            borderWidth: 1,
                            titleFont: CHART_FONT,
                            bodyFont: CHART_FONT
                        }
                    },
                    scales: {
                        x: {
                            ticks: { color: '#94a3b8', font: CHART_FONT },
                            grid: { display: false }
                        },
                        y: {
                            ticks: { color: '#94a3b8', font: CHART_FONT, stepSize: 1 },
                            grid: { color: 'rgba(148, 163, 184, 0.08)' }
                        }
                    }
                }
            });
        }
    } catch (err) {
        console.error('Failed to init age chart:', err);
    }

    // 4. Chart 4: Children Interests Horizontal Bar Chart
    try {
        const ctxInt = document.getElementById('childrenInterestsChart');
        if (ctxInt) {
            if (window.superKayyemCharts.interestsChart) window.superKayyemCharts.interestsChart.destroy();
            window.superKayyemCharts.interestsChart = new Chart(ctxInt, {
                type: 'bar',
                data: {
                    labels: data.childrenInterestsChart.labels,
                    datasets: [
                        {
                            label: 'اهتمامات الأطفال',
                            data: data.childrenInterestsChart.childInterestCounts,
                            backgroundColor: '#f43f5e',
                            borderRadius: 6
                        },
                        {
                            label: 'القصص المتاحة',
                            data: data.childrenInterestsChart.availableStoriesCounts,
                            backgroundColor: '#0ea5e9',
                            borderRadius: 6
                        }
                    ]
                },
                options: {
                    indexAxis: 'y',
                    responsive: true,
                    maintainAspectRatio: false,
                    plugins: {
                        legend: {
                            labels: { color: '#e2e8f0', font: CHART_FONT }
                        },
                        tooltip: {
                            rtl: true,
                            backgroundColor: '#0f172a',
                            borderColor: '#334155',
                            borderWidth: 1,
                            titleFont: CHART_FONT,
                            bodyFont: CHART_FONT
                        }
                    },
                    scales: {
                        x: {
                            ticks: { color: '#94a3b8', font: CHART_FONT, stepSize: 1 },
                            grid: { color: 'rgba(148, 163, 184, 0.08)' }
                        },
                        y: {
                            ticks: { color: '#94a3b8', font: CHART_FONT },
                            grid: { display: false }
                        }
                    }
                }
            });
        }
    } catch (err) {
        console.error('Failed to init interests chart:', err);
    }
}

// Function to smoothly update charts and badges from new JSON data
export function updateDashboardData(rawNewData) {
    const newData = normalizeAnalytics(rawNewData);

    // Update Text Badges & KPIs
    const elLastUpdated = document.getElementById('lastUpdatedBadge');
    if (elLastUpdated) elLastUpdated.textContent = newData.lastUpdatedFormatted;

    const elMonthSales = document.getElementById('kpiMonthSales');
    if (elMonthSales) elMonthSales.textContent = newData.monthlySalesChart.currentMonthTotalSalesCount;

    const elMonthRevenue = document.getElementById('kpiMonthRevenue');
    if (elMonthRevenue) elMonthRevenue.textContent = Number(newData.monthlySalesChart.currentMonthTotalRevenue).toFixed(0);

    const elMonthStoryRevenue = document.getElementById('kpiMonthStoryRevenue');
    if (elMonthStoryRevenue) elMonthStoryRevenue.textContent = Number(newData.monthlySalesChart.currentMonthStorySalesRevenue).toFixed(0);

    const elMonthSubRevenue = document.getElementById('kpiMonthSubRevenue');
    if (elMonthSubRevenue) elMonthSubRevenue.textContent = Number(newData.currentMonthSubscriptionRevenue).toFixed(0);

    const elActiveSubs = document.getElementById('kpiActiveSubscribers');
    if (elActiveSubs) elActiveSubs.textContent = newData.activePremiumSubscribersCount;

    const elCurrentMonthSubRevenue = document.getElementById('kpiCurrentMonthSubRevenue');
    if (elCurrentMonthSubRevenue) elCurrentMonthSubRevenue.textContent = Number(newData.currentMonthSubscriptionRevenue).toFixed(0);

    const elTotalRevSubCard = document.getElementById('kpiTotalRevenueInSubCard');
    if (elTotalRevSubCard) elTotalRevSubCard.textContent = Number(newData.monthlySalesChart.currentMonthTotalRevenue).toFixed(0);

    const elBadgeSales = document.getElementById('chartBadgeSales');
    if (elBadgeSales) elBadgeSales.textContent = newData.monthlySalesChart.currentMonthTotalSalesCount;

    const elBadgeSubRevenue = document.getElementById('chartBadgeSubRevenue');
    if (elBadgeSubRevenue) elBadgeSubRevenue.textContent = Number(newData.currentMonthSubscriptionRevenue).toFixed(0) + ' ج.م';

    const elBadgeRevenue = document.getElementById('chartBadgeRevenue');
    if (elBadgeRevenue) elBadgeRevenue.textContent = Number(newData.monthlySalesChart.currentMonthTotalRevenue).toFixed(0) + ' ج.م';

    const elTopInterest = document.getElementById('kpiTopInterest');
    if (elTopInterest) elTopInterest.textContent = newData.mostPopularChildInterest;

    const elPopulatedAge = document.getElementById('kpiPopulatedAge');
    if (elPopulatedAge) elPopulatedAge.textContent = newData.mostPopulatedAgeGroup;

    // Update Chart 1 (Sales)
    if (window.superKayyemCharts.salesChart) {
        window.superKayyemCharts.salesChart.data.labels = newData.monthlySalesChart.labels;
        window.superKayyemCharts.salesChart.data.datasets[0].data = newData.monthlySalesChart.storiesSoldCounts;
        window.superKayyemCharts.salesChart.data.datasets[1].data = newData.monthlySalesChart.revenueAmounts;
        if (window.superKayyemCharts.salesChart.data.datasets[2]) {
            window.superKayyemCharts.salesChart.data.datasets[2].data = newData.monthlySalesChart.subscriptionRevenueAmounts;
        }
        window.superKayyemCharts.salesChart.update();
    }

    // Update Chart 2 (Categories)
    if (window.superKayyemCharts.categoryChart) {
        window.superKayyemCharts.categoryChart.data.labels = newData.categoryPieChart.labels;
        window.superKayyemCharts.categoryChart.data.datasets[0].data = newData.categoryPieChart.counts;
        window.superKayyemCharts.categoryChart.update();
    }

    // Update Chart 3 (Age)
    if (window.superKayyemCharts.ageChart) {
        window.superKayyemCharts.ageChart.data.labels = newData.ageGroupComparisonChart.labels;
        window.superKayyemCharts.ageChart.data.datasets[0].data = newData.ageGroupComparisonChart.storyCounts;
        window.superKayyemCharts.ageChart.data.datasets[1].data = newData.ageGroupComparisonChart.childCounts;
        window.superKayyemCharts.ageChart.update();
    }

    // Update Chart 4 (Interests)
    if (window.superKayyemCharts.interestsChart) {
        window.superKayyemCharts.interestsChart.data.labels = newData.childrenInterestsChart.labels;
        window.superKayyemCharts.interestsChart.data.datasets[0].data = newData.childrenInterestsChart.childInterestCounts;
        window.superKayyemCharts.interestsChart.data.datasets[1].data = newData.childrenInterestsChart.availableStoriesCounts;
        window.superKayyemCharts.interestsChart.update();
    }
}

// Live Periodic Polling Function (every 30 seconds)
export async function fetchLiveAnalytics() {
    const btn = document.getElementById('btnRefreshAnalytics');
    if (btn) btn.classList.add('opacity-50');

    try {
        const res = await fetch('/Admin/AnalyticsData');
        if (res.ok) {
            const json = await res.json();
            updateDashboardData(json);
        }
    } catch (err) {
        console.warn('Could not auto-refresh analytics data:', err);
    } finally {
        if (btn) btn.classList.remove('opacity-50');
    }
}

// PDF Export Function
export async function exportOfficialPdfReport() {
    const btn = document.getElementById('btnExportPdf');
    if (!btn) return;
    const originalText = btn.innerHTML;

    if (typeof html2pdf === 'undefined') {
        console.error('html2pdf is not defined');
        alert('تعذر تحميل مكتبة استخراج ملفات PDF. يرجى التأكد من اتصال الإنترنت أو تحديث الصفحة.');
        return;
    }

    btn.innerHTML = '<span>جارٍ تجهيز التقرير...</span>';
    btn.disabled = true;

    const reportElement = document.getElementById('pdfReportContainer');
    if (!reportElement) {
        btn.innerHTML = originalText;
        btn.disabled = false;
        return;
    }

    try {
        // 1. Capture crisp base64 images from the 4 rendered Chart.js canvases
        try {
            if (window.superKayyemCharts.salesChart && typeof window.superKayyemCharts.salesChart.toBase64Image === 'function') {
                const img = document.getElementById('pdfImgSales');
                if (img) img.src = window.superKayyemCharts.salesChart.toBase64Image();
            }
            if (window.superKayyemCharts.categoryChart && typeof window.superKayyemCharts.categoryChart.toBase64Image === 'function') {
                const img = document.getElementById('pdfImgCat');
                if (img) img.src = window.superKayyemCharts.categoryChart.toBase64Image();
            }
            if (window.superKayyemCharts.ageChart && typeof window.superKayyemCharts.ageChart.toBase64Image === 'function') {
                const img = document.getElementById('pdfImgAge');
                if (img) img.src = window.superKayyemCharts.ageChart.toBase64Image();
            }
            if (window.superKayyemCharts.interestsChart && typeof window.superKayyemCharts.interestsChart.toBase64Image === 'function') {
                const img = document.getElementById('pdfImgInt');
                if (img) img.src = window.superKayyemCharts.interestsChart.toBase64Image();
            }
        } catch (e) {
            console.warn('Could not export chart base64 image:', e);
        }

        // 2. Set current date & time
        const now = new Date();
        const dateStr = now.toLocaleDateString('ar-EG', { year: 'numeric', month: 'long', day: 'numeric', hour: '2-digit', minute: '2-digit' });
        const elDate = document.getElementById('pdfGenDate');
        if (elDate) elDate.textContent = dateStr;

        // 3. Render PDF via html2pdf
        reportElement.style.display = 'block';

        // Allow layout and images to paint
        await new Promise(r => setTimeout(r, 200));

        const opt = {
            margin: [8, 8, 8, 8],
            filename: `SuperKayyem_Status_Report_${now.toISOString().slice(0, 10).replace(/-/g, '_')}.pdf`,
            image: { type: 'jpeg', quality: 0.98 },
            html2canvas: { scale: 2, useCORS: true, logging: false },
            jsPDF: { unit: 'mm', format: 'a4', orientation: 'portrait' }
        };

        await html2pdf().set(opt).from(reportElement).save();
    } catch (err) {
        console.error('PDF export error:', err);
        alert('حدث خطأ أثناء استخراج التقرير بصيغة PDF. يرجى إعادة المحاولة.');
    } finally {
        reportElement.style.display = 'none';
        btn.innerHTML = originalText;
        btn.disabled = false;
    }
}

// Expose functions on window for inline event handlers if any
window.fetchLiveAnalytics = fetchLiveAnalytics;
window.exportOfficialPdfReport = exportOfficialPdfReport;

// DOM Ready: Initialize charts from data island and attach event listeners
document.addEventListener('DOMContentLoaded', function () {
    const dataIsland = document.getElementById('server-analytics-data');
    let initialAnalytics = {};
    if (dataIsland && dataIsland.textContent) {
        try {
            initialAnalytics = JSON.parse(dataIsland.textContent);
        } catch (err) {
            console.error('Error parsing initial analytics data island:', err);
        }
    }

    try {
        initCharts(initialAnalytics);
    } catch (e) {
        console.error('Error during initCharts:', e);
    }

    // Attach Manual Refresh
    const refreshBtn = document.getElementById('btnRefreshAnalytics');
    if (refreshBtn) {
        refreshBtn.addEventListener('click', fetchLiveAnalytics);
    }

    // Attach Export PDF
    const exportBtn = document.getElementById('btnExportPdf');
    if (exportBtn) {
        exportBtn.addEventListener('click', exportOfficialPdfReport);
    }

    // Periodic Polling: every 30 seconds
    setInterval(fetchLiveAnalytics, 30000);
});

