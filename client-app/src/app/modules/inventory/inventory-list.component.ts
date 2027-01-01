import { Component, OnInit } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { CommonModule } from '@angular/common';
import { catchError, forkJoin, of } from 'rxjs';

interface InventoryItem {
  id: number;
  productId: number;
  quantityOnHand: number;
  reorderLevel: number;
  warehouseLocation: string;
  lastRestocked: string;
}

interface ProductSummary {
  id: number;
  name: string;
}

@Component({
  selector: 'app-inventory-list',
  standalone: true,
  imports: [CommonModule],
  template: `
    <h2>Inventory</h2>
    <table *ngIf="items.length">
      <thead><tr><th>Product</th><th>On Hand</th><th>Reorder Level</th><th>Location</th><th>Last Restocked</th></tr></thead>
      <tbody>
        <tr *ngFor="let i of items" [class.low-stock]="i.quantityOnHand <= i.reorderLevel">
          <td>{{productNames.get(i.productId) ?? ('Product #' + i.productId)}}</td><td>{{i.quantityOnHand}}</td><td>{{i.reorderLevel}}</td><td>{{i.warehouseLocation}}</td><td>{{i.lastRestocked | date}}</td>
        </tr>
      </tbody>
    </table>
  `
})
export class InventoryListComponent implements OnInit {
  items: InventoryItem[] = [];
  productNames = new Map<number, string>();

  constructor(private http: HttpClient) {}

  ngOnInit() {
    forkJoin({
      inventory: this.http.get<InventoryItem[]>('/api/inventory'),
      products: this.http.get<ProductSummary[]>('/api/products').pipe(catchError(() => of([])))
    }).subscribe(({ inventory, products }) => {
      this.productNames = new Map(products.map(p => [p.id, p.name]));
      this.items = inventory;
    });
  }
}
