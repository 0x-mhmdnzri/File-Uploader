#!/usr/bin/env python3
# -*- coding: utf-8 -*-
(
    '\nSlide Generator - Generates HTML slides using design tokens\nALL styles MUST use CSS variables f'
    'rom design-tokens.css\nNO hardcoded colors, fonts, or spacing allowed\n'
)

import argparse
import json
from html import escape
from pathlib import Path
from datetime import datetime


def _e(value, default=''):
    """HTML-escape a user-supplied value for safe embedding in HTML content."""
    return escape(str(value if value is not None else default))


def _safe_url(url, default='#'):
    (
        'Validate and escape a URL for use in href attributes.\n\n    Only allows http://, https://, #,'
        ' and / schemes to prevent\n    javascript: URI injection (CWE-79).\n    '
    )
    if url and str(url).strip().lower().startswith(('http://', 'https://', '#', '/')):
        return escape(str(url), quote=True)
    return default


# Paths
SCRIPT_DIR = Path(__file__).parent
DATA_DIR = SCRIPT_DIR.parent / "data"
TOKENS_CSS = Path(__file__).resolve().parents[4] / "assets" / "design-tokens.css"
TOKENS_JSON = Path(__file__).resolve().parents[4] / "assets" / "design-tokens.json"
OUTPUT_DIR = Path(__file__).resolve().parents[4] / "assets" / "designs" / "slides"

# ============ BRAND-COMPLIANT SLIDE TEMPLATE ============
# ALL values reference CSS variables from design-tokens.css

SLIDE_TEMPLATE = (
    '<!DOCTYPE html>\n<html lang="en" data-theme="dark">\n<head>\n    <meta charset="UTF-8">\n    <me'
    'ta name="viewport" content="width=device-width, initial-scale=1.0">\n    <title>{title}</titl'
    'e>\n\n    <!-- Brand Fonts -->\n    <link rel="preconnect" href="https://fonts.googleapis.com">'
    '\n    <link href="https://fonts.googleapis.com/css2?family=Space+Grotesk:wght@500;600;700&fam'
    'ily=Inter:wght@400;500;600&family=JetBrains+Mono:wght@400&display=swap" rel="stylesheet">\n\n '
    '   <!-- Design Tokens - SINGLE SOURCE OF TRUTH -->\n    <link rel="stylesheet" href="{tokens_'
    'css_path}">\n\n    <style>\n        /* ============================================\n           '
    'STRICT TOKEN USAGE - NO HARDCODED VALUES\n           All styles MUST use var(--token-name)\n  '
    '         ============================================ */\n\n        * {{\n            margin: 0'
    ';\n            padding: 0;\n            box-sizing: border-box;\n        }}\n\n        html, body'
    ' {{\n            width: 100%;\n            height: 100%;\n        }}\n\n        body {{\n         '
    '   font-family: var(--typography-font-body);\n            background: var(--color-background)'
    ';\n            color: var(--color-foreground);\n            line-height: var(--primitive-lineH'
    'eight-relaxed);\n        }}\n\n        /* Slide Container - 16:9 aspect ratio */\n        .slide'
    '-deck {{\n            width: 100%;\n            max-width: 1920px;\n            margin: 0 auto;'
    '\n        }}\n\n        .slide {{\n            width: 100%;\n            aspect-ratio: 16 / 9;\n  '
    '          padding: var(--slide-padding);\n            background: var(--slide-bg);\n          '
    '  display: flex;\n            flex-direction: column;\n            position: relative;\n       '
    '     overflow: hidden;\n        }}\n\n        .slide + .slide {{\n            margin-top: var(--'
    'primitive-spacing-8);\n        }}\n\n        /* Background Variants */\n        .slide--surface '
    '{{\n            background: var(--slide-bg-surface);\n        }}\n\n        .slide--gradient {{\n'
    '            background: var(--slide-bg-gradient);\n        }}\n\n        .slide--glow::before {'
    "{\n            content: '';\n            position: absolute;\n            top: 50%;\n           "
    ' left: 50%;\n            transform: translate(-50%, -50%);\n            width: 150%;\n         '
    '   height: 150%;\n            background: var(--primitive-gradient-glow);\n            pointer'
    '-events: none;\n        }}\n\n        /* Typography - MUST use token fonts and sizes */\n       '
    ' h1, h2, h3, h4, h5, h6 {{\n            font-family: var(--typography-font-heading);\n        '
    '    font-weight: var(--primitive-fontWeight-bold);\n            line-height: var(--primitive-'
    'lineHeight-tight);\n        }}\n\n        .slide-title {{\n            font-size: var(--slide-ti'
    'tle-size);\n            background: var(--primitive-gradient-primary);\n            -webkit-ba'
    'ckground-clip: text;\n            -webkit-text-fill-color: transparent;\n            backgroun'
    'd-clip: text;\n        }}\n\n        .slide-heading {{\n            font-size: var(--slide-headi'
    'ng-size);\n            color: var(--color-foreground);\n        }}\n\n        .slide-subheading '
    '{{\n            font-size: var(--primitive-fontSize-3xl);\n            color: var(--color-fore'
    'ground-secondary);\n            font-weight: var(--primitive-fontWeight-medium);\n        }}\n\n'
    '        .slide-body {{\n            font-size: var(--slide-body-size);\n            color: var'
    '(--color-foreground-secondary);\n            max-width: 80ch;\n        }}\n\n        /* Brand Co'
    'lors - Primary/Secondary/Accent */\n        .text-primary {{ color: var(--color-primary); }}\n'
    '        .text-secondary {{ color: var(--color-secondary); }}\n        .text-accent {{ color: '
    'var(--color-accent); }}\n        .text-muted {{ color: var(--color-foreground-muted); }}\n\n   '
    '     .bg-primary {{ background: var(--color-primary); }}\n        .bg-secondary {{ background'
    ': var(--color-secondary); }}\n        .bg-accent {{ background: var(--color-accent); }}\n     '
    '   .bg-surface {{ background: var(--color-surface); }}\n\n        /* Cards - Using component t'
    'okens */\n        .card {{\n            background: var(--card-bg);\n            border: 1px so'
    'lid var(--card-border);\n            border-radius: var(--card-radius);\n            padding: '
    'var(--card-padding);\n            box-shadow: var(--card-shadow);\n            transition: bor'
    'der-color var(--primitive-duration-base) var(--primitive-easing-out);\n        }}\n\n        .c'
    'ard:hover {{\n            border-color: var(--card-border-hover);\n        }}\n\n        /* Butt'
    'ons - Using component tokens */\n        .btn {{\n            display: inline-flex;\n          '
    '  align-items: center;\n            justify-content: center;\n            padding: var(--butto'
    'n-primary-padding-y) var(--button-primary-padding-x);\n            border-radius: var(--butto'
    'n-primary-radius);\n            font-size: var(--button-primary-font-size);\n            font-'
    'weight: var(--button-primary-font-weight);\n            font-family: var(--typography-font-bo'
    'dy);\n            text-decoration: none;\n            cursor: pointer;\n            border: non'
    'e;\n            transition: all var(--primitive-duration-base) var(--primitive-easing-out);\n '
    '       }}\n\n        .btn-primary {{\n            background: var(--button-primary-bg);\n       '
    '     color: var(--button-primary-fg);\n            box-shadow: var(--button-primary-shadow);\n'
    '        }}\n\n        .btn-primary:hover {{\n            background: var(--button-primary-bg-ho'
    'ver);\n        }}\n\n        .btn-secondary {{\n            background: transparent;\n           '
    ' color: var(--color-primary);\n            border: 2px solid var(--color-primary);\n        }}'
    '\n\n        /* Layout Utilities */\n        .flex {{ display: flex; }}\n        .flex-col {{ fle'
    'x-direction: column; }}\n        .items-center {{ align-items: center; }}\n        .justify-ce'
    'nter {{ justify-content: center; }}\n        .justify-between {{ justify-content: space-betwe'
    'en; }}\n        .gap-4 {{ gap: var(--primitive-spacing-4); }}\n        .gap-6 {{ gap: var(--pr'
    'imitive-spacing-6); }}\n        .gap-8 {{ gap: var(--primitive-spacing-8); }}\n\n        .grid '
    '{{ display: grid; }}\n        .grid-2 {{ grid-template-columns: repeat(2, 1fr); }}\n        .g'
    'rid-3 {{ grid-template-columns: repeat(3, 1fr); }}\n        .grid-4 {{ grid-template-columns:'
    ' repeat(4, 1fr); }}\n\n        .text-center {{ text-align: center; }}\n        .mt-auto {{ marg'
    'in-top: auto; }}\n        .mb-4 {{ margin-bottom: var(--primitive-spacing-4); }}\n        .mb-'
    '6 {{ margin-bottom: var(--primitive-spacing-6); }}\n        .mb-8 {{ margin-bottom: var(--pri'
    'mitive-spacing-8); }}\n\n        /* Metric Cards */\n        .metric {{\n            text-align:'
    ' center;\n            padding: var(--primitive-spacing-6);\n        }}\n\n        .metric-value '
    '{{\n            font-family: var(--typography-font-heading);\n            font-size: var(--pri'
    'mitive-fontSize-6xl);\n            font-weight: var(--primitive-fontWeight-bold);\n           '
    ' background: var(--primitive-gradient-primary);\n            -webkit-background-clip: text;\n '
    '           -webkit-text-fill-color: transparent;\n            background-clip: text;\n        '
    '}}\n\n        .metric-label {{\n            font-size: var(--primitive-fontSize-lg);\n          '
    '  color: var(--color-foreground-secondary);\n            margin-top: var(--primitive-spacing-'
    '2);\n        }}\n\n        /* Feature List */\n        .feature-item {{\n            display: fle'
    'x;\n            align-items: flex-start;\n            gap: var(--primitive-spacing-4);\n       '
    '     padding: var(--primitive-spacing-4) 0;\n        }}\n\n        .feature-icon {{\n           '
    ' width: 48px;\n            height: 48px;\n            border-radius: var(--primitive-radius-lg'
    ');\n            background: var(--color-surface-elevated);\n            display: flex;\n       '
    '     align-items: center;\n            justify-content: center;\n            color: var(--colo'
    'r-primary);\n            font-size: var(--primitive-fontSize-xl);\n            flex-shrink: 0;'
    '\n        }}\n\n        .feature-content h4 {{\n            font-size: var(--primitive-fontSize-'
    'xl);\n            color: var(--color-foreground);\n            margin-bottom: var(--primitive-'
    'spacing-2);\n        }}\n\n        .feature-content p {{\n            color: var(--color-foregro'
    'und-secondary);\n            font-size: var(--primitive-fontSize-base);\n        }}\n\n        /'
    '* Testimonial */\n        .testimonial {{\n            background: var(--color-surface);\n     '
    '       border-radius: var(--primitive-radius-xl);\n            padding: var(--primitive-spaci'
    'ng-8);\n            border-left: 4px solid var(--color-primary);\n        }}\n\n        .testimo'
    'nial-quote {{\n            font-size: var(--primitive-fontSize-2xl);\n            color: var(-'
    '-color-foreground);\n            font-style: italic;\n            margin-bottom: var(--primiti'
    've-spacing-6);\n        }}\n\n        .testimonial-author {{\n            font-size: var(--primi'
    'tive-fontSize-lg);\n            color: var(--color-primary);\n            font-weight: var(--p'
    'rimitive-fontWeight-semibold);\n        }}\n\n        .testimonial-role {{\n            font-siz'
    'e: var(--primitive-fontSize-base);\n            color: var(--color-foreground-muted);\n       '
    ' }}\n\n        /* Badge/Tag */\n        .badge {{\n            display: inline-block;\n          '
    '  padding: var(--primitive-spacing-2) var(--primitive-spacing-4);\n            background: va'
    'r(--color-surface-elevated);\n            border-radius: var(--primitive-radius-full);\n      '
    '      font-size: var(--primitive-fontSize-sm);\n            color: var(--color-accent);\n     '
    '       font-weight: var(--primitive-fontWeight-medium);\n        }}\n\n        /* Chart Contain'
    'er */\n        .chart-container {{\n            background: var(--color-surface);\n            '
    'border-radius: var(--primitive-radius-xl);\n            padding: var(--primitive-spacing-6);\n'
    '            height: 100%;\n            display: flex;\n            flex-direction: column;\n   '
    '     }}\n\n        .chart-title {{\n            font-family: var(--typography-font-heading);\n  '
    '          font-size: var(--primitive-fontSize-xl);\n            color: var(--color-foreground'
    ');\n            margin-bottom: var(--primitive-spacing-4);\n        }}\n\n        /* CSS-only Ba'
    'r Chart */\n        .bar-chart {{\n            display: flex;\n            align-items: flex-en'
    'd;\n            gap: var(--primitive-spacing-4);\n            height: 200px;\n            paddi'
    'ng-top: var(--primitive-spacing-4);\n        }}\n\n        .bar {{\n            flex: 1;\n       '
    '     background: var(--primitive-gradient-primary);\n            border-radius: var(--primiti'
    've-radius-md) var(--primitive-radius-md) 0 0;\n            position: relative;\n            mi'
    'n-width: 40px;\n        }}\n\n        .bar-label {{\n            position: absolute;\n           '
    ' bottom: -30px;\n            left: 50%;\n            transform: translateX(-50%);\n            '
    'font-size: var(--primitive-fontSize-sm);\n            color: var(--color-foreground-muted);\n '
    '           white-space: nowrap;\n        }}\n\n        .bar-value {{\n            position: abso'
    'lute;\n            top: -25px;\n            left: 50%;\n            transform: translateX(-50%)'
    ';\n            font-size: var(--primitive-fontSize-sm);\n            color: var(--color-foregr'
    'ound);\n            font-weight: var(--primitive-fontWeight-semibold);\n        }}\n\n        /*'
    ' Progress Bar */\n        .progress {{\n            height: 12px;\n            background: var('
    '--color-surface-elevated);\n            border-radius: var(--primitive-radius-full);\n        '
    '    overflow: hidden;\n        }}\n\n        .progress-fill {{\n            height: 100%;\n      '
    '      background: var(--primitive-gradient-primary);\n            border-radius: var(--primit'
    'ive-radius-full);\n        }}\n\n        /* Footer */\n        .slide-footer {{\n            marg'
    'in-top: auto;\n            display: flex;\n            justify-content: space-between;\n       '
    '     align-items: center;\n            padding-top: var(--primitive-spacing-6);\n            b'
    'order-top: 1px solid var(--color-border);\n            color: var(--color-foreground-muted);\n'
    '            font-size: var(--primitive-fontSize-sm);\n        }}\n\n        /* Glow Effects */\n'
    '        .glow-coral {{\n            box-shadow: var(--primitive-shadow-glow-coral);\n        }'
    '}\n\n        .glow-purple {{\n            box-shadow: var(--primitive-shadow-glow-purple);\n    '
    '    }}\n\n        .glow-mint {{\n            box-shadow: var(--primitive-shadow-glow-mint);\n   '
    '     }}\n    </style>\n</head>\n<body>\n    <div class="slide-deck">\n        {slides_content}\n  '
    '  </div>\n</body>\n</html>\n'
)


# ============ SLIDE GENERATORS ============


def generate_title_slide(data):
    """Title slide with gradient headline"""
    return (
        '\n    <section class="slide slide--glow flex flex-col items-center justify-center text-center'
        '">\n        <div class="badge mb-6">'
        f"{_e(data.get('badge', 'Pitch Deck'))}"
        '</div>\n        <h1 class="slide-title mb-6">'
        f"{_e(data.get('title', 'Your Title Here'))}"
        '</h1>\n        <p class="slide-subheading mb-8">'
        f"{_e(data.get('subtitle', 'Your compelling subtitle'))}"
        '</p>\n        <div class="flex gap-4">\n            <a href="#" class="btn btn-primary">'
        f"{_e(data.get('cta', 'Get Started'))}"
        '</a>\n            <a href="#" class="btn btn-secondary">'
        f"{_e(data.get('secondary_cta', 'Learn More'))}"
        '</a>\n        </div>\n        <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('date', datetime.now().strftime('%B %Y')))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_problem_slide(data):
    """Problem statement slide using PAS formula"""
    return (
        '\n    <section class="slide slide--surface">\n        <div class="badge mb-6">The Problem</div'
        '>\n        <h2 class="slide-heading mb-8">'
        f"{_e(data.get('headline', 'The problem your audience faces'))}"
        '</h2>\n        <div class="grid grid-3 gap-8">\n            <div class="card">\n               '
        ' <div class="text-primary" style="font-size: var(--primitive-fontSize-4xl); margin-bottom: v'
        'ar(--primitive-spacing-4);">01</div>\n                <h4 style="margin-bottom: var(--primiti'
        've-spacing-2); font-size: var(--primitive-fontSize-xl);">'
        f"{_e(data.get('pain_1_title', 'Pain Point 1'))}"
        '</h4>\n                <p class="text-muted">'
        f"{_e(data.get('pain_1_desc', 'Description of the first pain point'))}"
        '</p>\n            </div>\n            <div class="card">\n                <div class="text-seco'
        'ndary" style="font-size: var(--primitive-fontSize-4xl); margin-bottom: var(--primitive-spaci'
        'ng-4);">02</div>\n                <h4 style="margin-bottom: var(--primitive-spacing-2); font-'
        'size: var(--primitive-fontSize-xl);">'
        f"{_e(data.get('pain_2_title', 'Pain Point 2'))}"
        '</h4>\n                <p class="text-muted">'
        f"{_e(data.get('pain_2_desc', 'Description of the second pain point'))}"
        '</p>\n            </div>\n            <div class="card">\n                <div class="text-acce'
        'nt" style="font-size: var(--primitive-fontSize-4xl); margin-bottom: var(--primitive-spacing-'
        '4);">03</div>\n                <h4 style="margin-bottom: var(--primitive-spacing-2); font-siz'
        'e: var(--primitive-fontSize-xl);">'
        f"{_e(data.get('pain_3_title', 'Pain Point 3'))}"
        '</h4>\n                <p class="text-muted">'
        f"{_e(data.get('pain_3_desc', 'Description of the third pain point'))}"
        '</p>\n            </div>\n        </div>\n        <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('page', '2'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_solution_slide(data):
    """Solution slide with feature highlights"""
    return (
        '\n    <section class="slide">\n        <div class="badge mb-6">The Solution</div>\n        <h2 '
        'class="slide-heading mb-8">'
        f"{_e(data.get('headline', 'How we solve this'))}"
        '</h2>\n        <div class="flex gap-8" style="flex: 1;">\n            <div style="flex: 1;">\n '
        '               <div class="feature-item">\n                    <div class="feature-icon">&#10'
        '003;</div>\n                    <div class="feature-content">\n                        <h4>'
        f"{_e(data.get('feature_1_title', 'Feature 1'))}"
        '</h4>\n                        <p>'
        f"{_e(data.get('feature_1_desc', 'Description of feature 1'))}"
        '</p>\n                    </div>\n                </div>\n                <div class="feature-i'
        'tem">\n                    <div class="feature-icon">&#10003;</div>\n                    <div '
        'class="feature-content">\n                        <h4>'
        f"{_e(data.get('feature_2_title', 'Feature 2'))}"
        '</h4>\n                        <p>'
        f"{_e(data.get('feature_2_desc', 'Description of feature 2'))}"
        '</p>\n                    </div>\n                </div>\n                <div class="feature-i'
        'tem">\n                    <div class="feature-icon">&#10003;</div>\n                    <div '
        'class="feature-content">\n                        <h4>'
        f"{_e(data.get('feature_3_title', 'Feature 3'))}"
        '</h4>\n                        <p>'
        f"{_e(data.get('feature_3_desc', 'Description of feature 3'))}"
        '</p>\n                    </div>\n                </div>\n            </div>\n            <div s'
        'tyle="flex: 1;" class="card flex items-center justify-center">\n                <div class="t'
        'ext-center">\n                    <div class="text-accent" style="font-size: 80px; margin-bot'
        'tom: var(--primitive-spacing-4);">&#9670;</div>\n                    <p class="text-muted">Pr'
        'oduct screenshot or demo</p>\n                </div>\n            </div>\n        </div>\n      '
        '  <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('page', '3'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_metrics_slide(data):
    """Traction/metrics slide with large numbers"""
    metrics = data.get(
        'metrics',
        [
            {'value': '10K+', 'label': 'Active Users'},
            {'value': '95%', 'label': 'Retention Rate'},
            {'value': '3x', 'label': 'Revenue Growth'},
            {'value': '$2M', 'label': 'ARR'},
        ],
    )

    metrics_html = ''.join(
        [
            (
                '\n        <div class="card metric">\n            <div class="metric-value">'
                f"{_e(m.get('value', ''))}"
                '</div>\n            <div class="metric-label">'
                f"{_e(m.get('label', ''))}"
                '</div>\n        </div>\n    '
            )
            for m in metrics[:4]
        ]
    )

    return (
        '\n    <section class="slide slide--surface slide--glow">\n        <div class="badge mb-6">Trac'
        'tion</div>\n        <h2 class="slide-heading mb-8 text-center">'
        f"{_e(data.get('headline', 'Our Growth'))}"
        '</h2>\n        <div class="grid grid-4 gap-6" style="flex: 1; align-items: center;">\n        '
        '    '
        f'{metrics_html}'
        '\n        </div>\n        <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('page', '4'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_chart_slide(data):
    """Chart slide with CSS bar chart"""
    bars = data.get(
        'bars',
        [
            {'label': 'Q1', 'value': 40},
            {'label': 'Q2', 'value': 60},
            {'label': 'Q3', 'value': 80},
            {'label': 'Q4', 'value': 100},
        ],
    )

    bars_html = ''.join(
        [
            (
                '\n        <div class="bar" style="height: '
                f"{int(b.get('value', 0))}"
                '%;">\n            <span class="bar-value">'
                f"{_e(b.get('display', str(b.get('value', 0)) + '%'))}"
                '</span>\n            <span class="bar-label">'
                f"{_e(b.get('label', ''))}"
                '</span>\n        </div>\n    '
            )
            for b in bars
        ]
    )

    return (
        '\n    <section class="slide">\n        <div class="badge mb-6">'
        f"{_e(data.get('badge', 'Growth'))}"
        '</div>\n        <h2 class="slide-heading mb-8">'
        f"{_e(data.get('headline', 'Revenue Growth'))}"
        '</h2>\n        <div class="chart-container" style="flex: 1;">\n            <div class="chart-t'
        'itle">'
        f"{_e(data.get('chart_title', 'Quarterly Revenue'))}"
        '</div>\n            <div class="bar-chart" style="flex: 1; padding-bottom: 40px;">\n          '
        '      '
        f'{bars_html}'
        '\n            </div>\n        </div>\n        <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('page', '5'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_testimonial_slide(data):
    """Social proof slide"""
    return (
        '\n    <section class="slide slide--surface flex flex-col justify-center">\n        <div class='
        '"badge mb-6">What They Say</div>\n        <div class="testimonial" style="max-width: 900px;">'
        '\n            <p class="testimonial-quote">"'
        f"{_e(data.get('quote', 'This product changed how we work. Incredible results.'))}"
        '"</p>\n            <p class="testimonial-author">'
        f"{_e(data.get('author', 'Jane Doe'))}"
        '</p>\n            <p class="testimonial-role">'
        f"{_e(data.get('role', 'CEO, Example Company'))}"
        '</p>\n        </div>\n        <div class="slide-footer">\n            <span>'
        f"{_e(data.get('company', 'Company Name'))}"
        '</span>\n            <span>'
        f"{_e(data.get('page', '6'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


def generate_cta_slide(data):
    """Closing CTA slide"""
    return (
        '\n    <section class="slide slide--gradient flex flex-col items-center justify-center text-ce'
        'nter">\n        <h2 class="slide-heading mb-6" style="color: var(--color-foreground);">'
        f"{_e(data.get('headline', 'Ready to get started?'))}"
        '</h2>\n        <p class="slide-body mb-8" style="color: rgba(255,255,255,0.8);">'
        f"{_e(data.get('subheadline', 'Join thousands of teams already using our solution.'))}"
        '</p>\n        <div class="flex gap-4">\n            <a href="'
        f"{_safe_url(data.get('cta_url', '#'))}"
        '" class="btn" style="background: var(--color-foreground); color: var(--color-primary);">'
        f"{_e(data.get('cta', 'Start Free Trial'))}"
        '</a>\n        </div>\n        <div class="slide-footer" style="border-color: rgba(255,255,255,'
        '0.2); color: rgba(255,255,255,0.6);">\n            <span>'
        f"{_e(data.get('contact', 'contact@example.com'))}"
        '</span>\n            <span>'
        f"{_e(data.get('website', 'www.example.com'))}"
        '</span>\n        </div>\n    </section>\n    '
    )


# Slide type mapping
SLIDE_GENERATORS = {
    'title': generate_title_slide,
    'problem': generate_problem_slide,
    'solution': generate_solution_slide,
    'metrics': generate_metrics_slide,
    'traction': generate_metrics_slide,
    'chart': generate_chart_slide,
    'testimonial': generate_testimonial_slide,
    'cta': generate_cta_slide,
    'closing': generate_cta_slide,
}


def generate_deck(slides_data, title="Pitch Deck"):
    """Generate complete deck from slide data list"""
    slides_html = ""
    for slide in slides_data:
        slide_type = slide.get('type', 'title')
        generator = SLIDE_GENERATORS.get(slide_type)
        if generator:
            slides_html += generator(slide)
        else:
            print(f"Warning: Unknown slide type '{slide_type}'")

    # Calculate relative path to tokens CSS
    tokens_rel_path = "../../../assets/design-tokens.css"

    return SLIDE_TEMPLATE.format(title=escape(str(title)), tokens_css_path=tokens_rel_path, slides_content=slides_html)


def main():
    parser = argparse.ArgumentParser(description="Generate brand-compliant slides")
    parser.add_argument("--json", "-j", help="JSON file with slide data")
    parser.add_argument("--output", "-o", help="Output HTML file path")
    parser.add_argument("--demo", action="store_true", help="Generate demo deck")

    args = parser.parse_args()

    if args.demo:
        # Demo deck showcasing all slide types
        demo_slides = [
            {
                'type': 'title',
                'badge': 'Investor Deck 2024',
                'title': 'ClaudeKit Marketing',
                'subtitle': 'Your AI marketing team. Always on.',
                'cta': 'Join Waitlist',
                'secondary_cta': 'See Demo',
                'company': 'ClaudeKit',
                'date': 'December 2024',
            },
            {
                'type': 'problem',
                'headline': 'Marketing teams are drowning',
                'pain_1_title': 'Content Overload',
                'pain_1_desc': 'Need to produce 10x content with same headcount',
                'pain_2_title': 'Tool Fatigue',
                'pain_2_desc': '15+ tools that don\'t talk to each other',
                'pain_3_title': 'No Time to Think',
                'pain_3_desc': 'Strategy suffers when execution consumes all hours',
                'company': 'ClaudeKit',
                'page': '2',
            },
            {
                'type': 'solution',
                'headline': 'AI agents that actually get marketing',
                'feature_1_title': 'Content Creation',
                'feature_1_desc': 'Blog posts, social, email - all on brand, all on time',
                'feature_2_title': 'Campaign Management',
                'feature_2_desc': 'Multi-channel orchestration with one command',
                'feature_3_title': 'Analytics & Insights',
                'feature_3_desc': 'Real-time optimization without the spreadsheets',
                'company': 'ClaudeKit',
                'page': '3',
            },
            {
                'type': 'metrics',
                'headline': 'Early traction speaks volumes',
                'metrics': [
                    {'value': '500+', 'label': 'Beta Users'},
                    {'value': '85%', 'label': 'Weekly Active'},
                    {'value': '4.9', 'label': 'NPS Score'},
                    {'value': '50hrs', 'label': 'Saved/Week'},
                ],
                'company': 'ClaudeKit',
                'page': '4',
            },
            {
                'type': 'chart',
                'badge': 'Revenue',
                'headline': 'Growing month over month',
                'chart_title': 'MRR Growth ($K)',
                'bars': [
                    {'label': 'Sep', 'value': 20, 'display': '$5K'},
                    {'label': 'Oct', 'value': 40, 'display': '$12K'},
                    {'label': 'Nov', 'value': 70, 'display': '$28K'},
                    {'label': 'Dec', 'value': 100, 'display': '$45K'},
                ],
                'company': 'ClaudeKit',
                'page': '5',
            },
            {
                'type': 'testimonial',
                'quote': (
                    (
                        'ClaudeKit replaced 3 tools and 2 contractors. Our content output tripled whi'
                        'le costs dropped 60%.'
                    )
                ),
                'author': 'Sarah Chen',
                'role': 'Head of Marketing, TechStartup',
                'company': 'ClaudeKit',
                'page': '6',
            },
            {
                'type': 'cta',
                'headline': 'Ship campaigns while you sleep',
                'subheadline': 'Early access available. Limited spots.',
                'cta': 'Join the Waitlist',
                'contact': 'hello@claudekit.ai',
                'website': 'claudekit.ai',
            },
        ]

        html = generate_deck(demo_slides, "ClaudeKit Marketing - Pitch Deck")

        OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
        output_path = OUTPUT_DIR / f"demo-pitch-{datetime.now().strftime('%y%m%d')}.html"
        output_path.write_text(html, encoding='utf-8')
        print(f"Demo deck generated: {output_path}")

    elif args.json:
        with open(args.json, 'r') as f:
            data = json.load(f)

        html = generate_deck(data.get('slides', []), data.get('title', 'Presentation'))

        output_path = (
            Path(args.output) if args.output else OUTPUT_DIR / f"deck-{datetime.now().strftime('%y%m%d-%H%M')}.html"
        )
        output_path.parent.mkdir(parents=True, exist_ok=True)
        output_path.write_text(html, encoding='utf-8')
        print(f"Deck generated: {output_path}")

    else:
        parser.print_help()


if __name__ == "__main__":
    main()
