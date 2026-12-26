import { Component, EventEmitter, Input, OnDestroy, Output, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';

/** "?search=..." من البحث العام - بتبدأ فيه خانة بحث الصفحة. اختياري: الاختبارات بلا Router. */
export function searchFromRoute(): string {
  return inject(ActivatedRoute, { optional: true })?.snapshot?.queryParamMap?.get('search') ?? '';
}

/** خانة بحث فوق جدول - بتبعت بعد ما يوقف كتابة. */
@Component({
  selector: 'app-list-search',
  standalone: true,
  imports: [FormsModule],
  template: `<input type="search" [attr.aria-label]="placeholder" [placeholder]="placeholder" [ngModel]="value" (ngModelChange)="onChange($event)" />`,
  styles: `
    :host { display: flex; margin-bottom: 14px; }
    input {
      flex: 1; min-width: 0; height: 42px; padding: 0 14px; border: 1px solid var(--line); border-radius: 11px;
      background: var(--surface-2); font-size: 13.5px; color: var(--ink); outline: 0;
    }
    input:focus { border-color: var(--accent); }
  `
})
export class ListSearchComponent implements OnDestroy {
  @Input() value = '';
  @Input() placeholder = 'بحث…';
  @Output() readonly searched = new EventEmitter<string>();
  private handle: ReturnType<typeof setTimeout> | null = null;

  onChange(value: string): void {
    this.value = value;
    if (this.handle) clearTimeout(this.handle);
    this.handle = setTimeout(() => this.searched.emit(value.trim()), 300);
  }

  ngOnDestroy(): void {
    if (this.handle) clearTimeout(this.handle);
  }
}
